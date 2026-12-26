using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace SlideVoice.Services;

/// <summary>
/// Нейросетевой синтез речи Piper, работающий прямо на компьютере — без интернета.
///
/// Piper и голоса упакованы внутрь SlideVoice.exe (ресурс piper.zip). При первом
/// использовании они распаковываются в C:\ProgramData\SlideVoice\piper — в путь
/// только из латинских букв, потому что Piper не понимает пути с кириллицей.
/// Повторно распаковка выполняется, только если вышла новая версия программы.
/// Звук забирается напрямую из потока вывода Piper, без временных файлов.
/// </summary>
public sealed class PiperVoiceEngine
{
    private const string ResourceName = "piper.zip";
    private const string MarkerFile = "slidevoice-version.txt";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly Assembly _assembly = typeof(PiperVoiceEngine).Assembly;
    private readonly string _besideExe = Path.Combine(AppContext.BaseDirectory, "piper");
    private readonly SemaphoreSlim _gate = new(2, 2);
    private readonly SemaphoreSlim _prepare = new(1, 1);
    private readonly Dictionary<string, int> _sampleRates = new();
    private IReadOnlyList<string>? _voices;
    private string? _workFolder;

    private bool HasEmbedded => _assembly.GetManifestResourceInfo(ResourceName) is not null;
    private bool HasBesideExe => File.Exists(Path.Combine(_besideExe, "piper.exe"));

    public bool IsAvailable => (HasEmbedded || HasBesideExe) && InstalledVoices().Count > 0;

    /// <summary>Описание, откуда берутся голоса, — для отчёта «Проверить голоса».</summary>
    public string Location => _workFolder ?? (HasEmbedded ? "внутри SlideVoice.exe" : _besideExe);

    /// <summary>Имена голосов, например ru_RU-irina-medium (читаются без распаковки).</summary>
    public IReadOnlyList<string> InstalledVoices()
    {
        if (_voices is not null) return _voices;
        var names = new List<string>();
        try
        {
            if (HasEmbedded)
            {
                using var stream = _assembly.GetManifestResourceStream(ResourceName)!;
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                names.AddRange(zip.Entries
                    .Where(e => e.FullName.Replace('\\', '/').StartsWith("voices/", StringComparison.OrdinalIgnoreCase)
                                && e.Name.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase))
                    .Select(e => Path.GetFileNameWithoutExtension(e.Name)));
            }
            else if (Directory.Exists(Path.Combine(_besideExe, "voices")))
            {
                names.AddRange(Directory.GetFiles(Path.Combine(_besideExe, "voices"), "*.onnx")
                    .Select(f => Path.GetFileNameWithoutExtension(f) ?? ""));
            }
        }
        catch (Exception ex)
        {
            Log.Error("Список голосов Piper", ex);
        }
        _voices = names.Where(n => n.Length > 0).Distinct().OrderBy(n => n).ToList();
        return _voices;
    }

    /// <param name="rate">Скорость от −10 до +10.</param>
    public async Task<AudioClip> SynthesizeAsync(string text, string voice, int rate, CancellationToken ct)
    {
        var folder = await PrepareFolderAsync();
        var exe = Path.Combine(folder, "piper.exe");
        var model = Path.Combine(folder, "voices", voice + ".onnx");
        if (!File.Exists(exe)) throw new FileNotFoundException($"Не найдена программа Piper ({folder}).", exe);
        if (!File.Exists(model)) throw new FileNotFoundException($"Не найден голос {voice}.", model);

        // length_scale: больше — медленнее. Скорость +10 → 0.6, −10 → 1.4
        var lengthScale = Math.Clamp(1.0 - rate * 0.04, 0.5, 1.6).ToString("0.00", CultureInfo.InvariantCulture);
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = folder,
        };
        foreach (var arg in new[] { "--model", model, "--output_raw", "--length_scale", lengthScale })
            info.ArgumentList.Add(arg);

        await _gate.WaitAsync(ct);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            using var process = Process.Start(info) ?? throw new IOException("Не удалось запустить Piper.");
            using var killOnCancel = timeout.Token.Register(() =>
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception) { }
            });

            var errors = process.StandardError.ReadToEndAsync();
            using var pcm = new MemoryStream();
            var reading = process.StandardOutput.BaseStream.CopyToAsync(pcm);

            await process.StandardInput.WriteLineAsync(text.Replace('\r', ' ').Replace('\n', ' '));
            process.StandardInput.Close();
            await reading;
            await process.WaitForExitAsync(CancellationToken.None);
            ct.ThrowIfCancellationRequested();

            if (process.ExitCode != 0 || pcm.Length == 0)
            {
                var details = (await errors).Trim();
                if (process.ExitCode == -1073741515)   // 0xC0000135: не найдена системная библиотека
                    details = "не хватает библиотек Visual C++. " + details;
                throw new IOException($"Piper не смог синтезировать речь (код {process.ExitCode}): {details}");
            }

            var sampleRate = SampleRate(model);
            var bytes = pcm.ToArray();
            return await Task.Run(() => AudioClip.FromPcm16(bytes, sampleRate), ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    // ----- подготовка папки ----------------------------------------------

    private async Task<string> PrepareFolderAsync()
    {
        if (_workFolder is not null) return _workFolder;
        await _prepare.WaitAsync();
        try
        {
            // Распаковка ~150 МБ — в фоне, чтобы окно не замирало
            _workFolder ??= await Task.Run(PrepareFolder);
            return _workFolder;
        }
        finally
        {
            _prepare.Release();
        }
    }

    private string PrepareFolder()
    {
        var target = SafeFolder();
        if (HasEmbedded)
        {
            var version = $"{_assembly.GetName().Version}-{ResourceLength()}";
            var marker = Path.Combine(target, MarkerFile);
            if (!File.Exists(marker) || File.ReadAllText(marker) != version)
            {
                Log.Info($"Распаковка голосов Piper в {target}");
                Directory.CreateDirectory(target);
                using var stream = _assembly.GetManifestResourceStream(ResourceName)!;
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                zip.ExtractToDirectory(target, overwriteFiles: true);
                File.WriteAllText(marker, version);
            }
            return target;
        }

        // Старый вариант сборки: папка piper рядом с программой
        if (_besideExe.All(c => c < 128)) return _besideExe;
        CopyIfChanged(_besideExe, target);
        return target;
    }

    /// <summary>Папка только из латинских букв: C:\ProgramData\SlideVoice\piper (или C:\SlideVoice\piper).</summary>
    private static string SafeFolder()
    {
        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SlideVoice", "piper");
        return folder.All(c => c < 128)
            ? folder
            : Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "SlideVoice", "piper");
    }

    private long ResourceLength()
    {
        using var stream = _assembly.GetManifestResourceStream(ResourceName);
        return stream?.Length ?? 0;
    }

    private static void CopyIfChanged(string source, string target)
    {
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            var targetInfo = new FileInfo(destination);
            if (targetInfo.Exists && targetInfo.Length == new FileInfo(file).Length) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    /// <summary>Частота дискретизации голоса из его файла настроек (.onnx.json).</summary>
    private int SampleRate(string model)
    {
        lock (_sampleRates)
        {
            if (_sampleRates.TryGetValue(model, out var known)) return known;
            var rate = 22050;
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(model + ".json"));
                if (json.RootElement.TryGetProperty("audio", out var audio)
                    && audio.TryGetProperty("sample_rate", out var value))
                    rate = value.GetInt32();
            }
            catch (Exception ex)
            {
                Log.Error("Настройки голоса Piper", ex);
            }
            _sampleRates[model] = rate;
            return rate;
        }
    }
}
