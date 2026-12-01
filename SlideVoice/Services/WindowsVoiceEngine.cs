using System.Globalization;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;

namespace SlideVoice.Services;

/// <summary>Голоса, установленные в Windows (SAPI). Работают без интернета.</summary>
public sealed class WindowsVoiceEngine
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    public IReadOnlyList<(string Name, string Culture)> InstalledVoices()
    {
        try
        {
            using var synth = new SpeechSynthesizer();
            return synth.GetInstalledVoices()
                .Where(v => v.Enabled)
                .Select(v => (v.VoiceInfo.Name, v.VoiceInfo.Culture.DisplayName))
                .ToList();
        }
        catch (Exception)
        {
            return Array.Empty<(string, string)>();
        }
    }

    /// <param name="voiceName">Имя голоса или null — русский голос, если он есть, иначе голос по умолчанию.</param>
    /// <param name="rate">Скорость SAPI от −10 до 10.</param>
    public async Task<AudioClip> SynthesizeAsync(string text, string? voiceName, int rate, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                using var synth = new SpeechSynthesizer();
                SelectVoice(synth, voiceName);
                synth.Rate = Math.Clamp(rate, -10, 10);
                using var pcm = new MemoryStream();
                synth.SetOutputToAudioStream(pcm,
                    new SpeechAudioFormatInfo(AudioClip.SampleRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
                synth.Speak(text);
                synth.SetOutputToNull();
                return AudioClip.FromPcm16(pcm.ToArray());
            }, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    private static void SelectVoice(SpeechSynthesizer synth, string? voiceName)
    {
        try
        {
            if (!string.IsNullOrEmpty(voiceName))
            {
                synth.SelectVoice(voiceName);
                return;
            }
            var russian = synth.GetInstalledVoices()
                .FirstOrDefault(v => v.Enabled && v.VoiceInfo.Culture.TwoLetterISOLanguageName == "ru");
            if (russian is not null) synth.SelectVoice(russian.VoiceInfo.Name);
        }
        catch (ArgumentException)
        {
            // Голос удалён из системы — остаётся голос по умолчанию
        }
        catch (InvalidOperationException)
        {
        }
    }
}
