using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace SlideVoice.Services;

/// <summary>
/// Нейросетевой синтез речи Piper, работающий прямо на компьютере — без интернета.
/// Программа и голоса лежат в папке «piper» рядом с SlideVoice.exe (их скачивает сборка на GitHub).
///
/// Piper не понимает пути с русскими буквами (например, C:\Users\Никита\…), поэтому при
/// необходимости папка копируется в C:\ProgramData\SlideVoice\piper, а звук забирается
/// напрямую из потока вывода, без временных файлов.
/// </summary>
public sealed class PiperVoiceEngine
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private readonly string _bundled = Path.Combine(AppContext.BaseDirectory, "piper");
    private readonly SemaphoreSlim _gate = new(2, 2);
    private readonly object _prepareLock = new();
    private readonly Dictionary<string, int> _sampleRates = new();
    private string? _workFolder;

    public bool IsAvailable => File.Exists(Path.Combine(_bundled, "piper.exe")) && InstalledVoices().Count > 0;

    /// <summary>Где искали Piper — для понятного сообщения об ошибке.</summary>
    public string BundledFolder => _bundled;

    /// <summary>Имена установленных голосов, например ru_RU-irina-medium.</summary>
    public IReadOnlyList<string> InstalledVoices()
    {
        var folder = Path.Combine(_bundled, "voices");
        if (!Directory.Exists(folder)) return Array.Empty<string>();
        return Directory.GetFiles(folder, "*.onnx")
            .Where(f => File.Exists(f + ".json"))
            .Select(f => Path.GetFileNameWithoutExtension(f) ?? "")
            .Where(n => n.Length > 0)
            .OrderBy(n => n)
            .ToList();
    }

    /// <param name="rate">Скорость от −10 до +10.</param>
    public async Task<AudioClip> SynthesizeAsync(string text, string voice, int rate, CancellationToken ct)
    {
        var folder = PrepareFolder();
        var exe = Path.Combine(folder, "piper.exe");
        var model = Path.Combine(folder, "voices", voice + ".onnx");
        if (!File.Exists(exe)) throw new FileNotFoundException($"Не найдена программа Piper в папке {_bundled}.", exe);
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
                if (process.ExitCode == -1073741515)   // 0xC0000135: не найдена DLL
                    details = "не хватает системных библиотек Visual C++. " + details;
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

    /// <summary>
    /// Папка, из которой запускается Piper. Если в пути есть не-латинские символы,
    /// Piper копируется в C:\ProgramData\SlideVoice\piper (один раз).
    /// </summary>
    private string PrepareFolder()
    {
        if (_workFolder is not null) return _workFolder;
        lock (_prepareLock)
        {
            if (_workFolder is not null) return _workFolder;
            if (_bundled.All(c => c < 128))
            {
                _workFolder = _bundled;
                return _workFolder;
            }

            var target = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SlideVoice", "piper");
            if (!target.All(c => c < 128))
                target = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "SlideVoice", "piper");

            CopyIfChanged(_bundled, target);
            Log.Info($"Piper скопирован в {target}, потому что путь {_bundled} содержит не-латинские символы.");
            _workFolder = target;
            return _workFolder;
        }
    }

    private static void CopyIfChanged(string source, string target)
    {
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var destination = Path.Combine(target, relative);
            var sourceInfo = new FileInfo(file);
            var targetInfo = new FileInfo(destination);
            if (targetInfo.Exists && targetInfo.Length == sourceInfo.Length) continue;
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
