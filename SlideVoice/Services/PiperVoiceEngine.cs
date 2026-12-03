using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace SlideVoice.Services;

/// <summary>
/// Нейросетевой синтез речи Piper, работающий прямо на компьютере — без интернета.
/// Программа и голоса лежат в папке «piper» рядом с SlideVoice.exe
/// (их скачивает сборка на GitHub). Звучит естественно, в отличие от голосов Windows.
/// </summary>
public sealed class PiperVoiceEngine
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private readonly string _folder = Path.Combine(AppContext.BaseDirectory, "piper");
    private readonly SemaphoreSlim _gate = new(2, 2);

    private string ExePath => Path.Combine(_folder, "piper.exe");
    private string VoicesFolder => Path.Combine(_folder, "voices");

    public bool IsAvailable => File.Exists(ExePath) && InstalledVoices().Count > 0;

    /// <summary>Имена установленных голосов, например ru_RU-irina-medium.</summary>
    public IReadOnlyList<string> InstalledVoices() =>
        Directory.Exists(VoicesFolder)
            ? Directory.GetFiles(VoicesFolder, "*.onnx")
                .Where(f => File.Exists(f + ".json"))
                .Select(f => Path.GetFileNameWithoutExtension(f))
                .OrderBy(n => n)
                .ToList()
            : new List<string>();

    /// <param name="rate">Скорость от −10 до +10.</param>
    public async Task<AudioClip> SynthesizeAsync(string text, string voice, int rate, CancellationToken ct)
    {
        var model = Path.Combine(VoicesFolder, voice + ".onnx");
        if (!File.Exists(ExePath)) throw new FileNotFoundException("Не найдена программа Piper рядом с SlideVoice.exe.", ExePath);
        if (!File.Exists(model)) throw new FileNotFoundException($"Не найден голос {voice}.", model);

        var tempFolder = Path.Combine(Path.GetTempPath(), "SlideVoice");
        Directory.CreateDirectory(tempFolder);
        var output = Path.Combine(tempFolder, $"piper-{Guid.NewGuid():N}.wav");
        // length_scale: больше — медленнее. Скорость +10 → 0.6, −10 → 1.4
        var lengthScale = Math.Clamp(1.0 - rate * 0.04, 0.5, 1.6).ToString("0.00", CultureInfo.InvariantCulture);

        var info = new ProcessStartInfo(ExePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = _folder,
        };
        foreach (var arg in new[] { "--model", model, "--output_file", output, "--length_scale", lengthScale })
            info.ArgumentList.Add(arg);

        await _gate.WaitAsync(ct);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            using var process = Process.Start(info) ?? throw new IOException("Не удалось запустить Piper.");
            using (timeout.Token.Register(() => { try { process.Kill(entireProcessTree: true); } catch (Exception) { } }))
            {
                var errors = process.StandardError.ReadToEndAsync();
                var outputText = process.StandardOutput.ReadToEndAsync();
                await process.StandardInput.WriteLineAsync(text.Replace('\r', ' ').Replace('\n', ' '));
                process.StandardInput.Close();
                await process.WaitForExitAsync(CancellationToken.None);
                await outputText;
                ct.ThrowIfCancellationRequested();
                if (process.ExitCode != 0 || !File.Exists(output))
                    throw new IOException($"Piper завершился с кодом {process.ExitCode}: {(await errors).Trim()}");
            }

            var wav = await File.ReadAllBytesAsync(output, ct);
            return await Task.Run(() => AudioClip.FromWav(wav), ct);
        }
        finally
        {
            _gate.Release();
            try { File.Delete(output); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
