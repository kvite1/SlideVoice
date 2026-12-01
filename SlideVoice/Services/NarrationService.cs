using System.IO;
using System.Globalization;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Text;
using System.Text.Json;
using SlideVoice.Models;

namespace SlideVoice.Services;

/// <summary>
/// Озвучивание презентации через встроенный синтезатор Windows (SAPI):
/// работает без интернета, поддерживает отмену и экспорт в WAV.
/// </summary>
public sealed class NarrationService : IDisposable
{
    private const int SampleRate = 22050;
    private const short Bits = 16;
    private const short Channels = 1;
    private const int BytesPerSecond = SampleRate * Bits / 8 * Channels;

    private readonly SpeechSynthesizer _synth = new();

    public NarrationService() => _synth.SetOutputToDefaultAudioDevice();

    public IReadOnlyList<VoiceOption> GetVoices()
    {
        var voices = new List<VoiceOption> { new(null, "Голос Windows по умолчанию") };
        try
        {
            voices.AddRange(_synth.GetInstalledVoices()
                .Where(v => v.Enabled)
                .Select(v => new VoiceOption(v.VoiceInfo.Name,
                    $"{v.VoiceInfo.Name} — {v.VoiceInfo.Culture.DisplayName}")));
        }
        catch (Exception)
        {
            // Нет доступа к голосам — остаётся голос по умолчанию
        }
        return voices;
    }

    /// <summary>Читает слайды вслух начиная с <paramref name="start"/>; progress получает номер текущего слайда в списке.</summary>
    public async Task NarrateAsync(IReadOnlyList<SlideContent> slides, int start, NarrationSettings settings,
                                   IProgress<int>? progress, CancellationToken ct)
    {
        Configure(_synth, settings);
        for (var i = start; i < slides.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(i);
            var text = SpeechText.Compose(slides[i], slides.Count, settings);
            foreach (var sentence in SpeechText.Sentences(text))
            {
                await SpeakAsync(sentence, ct);
                await Task.Delay(TimeSpan.FromSeconds(settings.SentencePause), ct);
            }
            if (i < slides.Count - 1)
                await Task.Delay(TimeSpan.FromSeconds(settings.SlidePause), ct);
        }
    }

    /// <summary>Пример звучания с указанными настройками.</summary>
    public async Task PreviewAsync(NarrationSettings settings, CancellationToken ct)
    {
        Configure(_synth, settings);
        foreach (var sentence in new[] { "Это пример озвучки.", "Так будет звучать ваша презентация.",
                                         "Между предложениями слышна пауза." })
        {
            await SpeakAsync(sentence, ct);
            await Task.Delay(TimeSpan.FromSeconds(settings.SentencePause), ct);
        }
    }

    /// <summary>
    /// Записывает озвучку в WAV. Рядом сохраняются тайминги слайдов (.json)
    /// и субтитры (.vtt), чтобы аудио можно было синхронизировать со слайдами.
    /// </summary>
    public Task<ExportResult> ExportAsync(IReadOnlyList<SlideContent> slides, NarrationSettings settings,
                                          string path, IProgress<(int Done, int Total)>? progress,
                                          CancellationToken ct) =>
        Task.Run(() =>
        {
            using var synth = new SpeechSynthesizer();
            Configure(synth, settings);
            var format = new SpeechAudioFormatInfo(SampleRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono);

            using var pcm = new MemoryStream();
            var timings = new List<SlideTiming>();
            var texts = new List<string>();

            for (var i = 0; i < slides.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report((i, slides.Count));
                var start = Position(pcm);
                var text = SpeechText.Compose(slides[i], slides.Count, settings);
                texts.Add(text);

                foreach (var sentence in SpeechText.Sentences(text))
                {
                    ct.ThrowIfCancellationRequested();
                    using var chunk = new MemoryStream();
                    synth.SetOutputToAudioStream(chunk, format);
                    synth.Speak(sentence);
                    synth.SetOutputToNull();
                    chunk.WriteTo(pcm);
                    WriteSilence(pcm, settings.SentencePause);
                }

                var speechEnd = Position(pcm);
                if (i < slides.Count - 1) WriteSilence(pcm, settings.SlidePause);
                timings.Add(new SlideTiming(slides[i].Number, slides[i].Title, start, speechEnd, Position(pcm)));
            }

            progress?.Report((slides.Count, slides.Count));
            WaveFile.Write(path, pcm.GetBuffer().AsSpan(0, (int)pcm.Length), SampleRate, Bits, Channels);
            WriteTimings(path, timings);
            WriteSubtitles(path, timings, texts);
            return new ExportResult(path, Position(pcm), timings);
        }, ct);

    public void Dispose() => _synth.Dispose();

    // ----------------------------------------------------------------------

    private async Task SpeakAsync(string text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var prompt = new Prompt(text);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnCompleted(object? sender, SpeakCompletedEventArgs e)
        {
            if (!ReferenceEquals(e.Prompt, prompt)) return;
            _synth.SpeakCompleted -= OnCompleted;
            if (e.Cancelled) done.TrySetCanceled(ct);
            else if (e.Error is not null) done.TrySetException(e.Error);
            else done.TrySetResult();
        }

        _synth.SpeakCompleted += OnCompleted;
        using var registration = ct.Register(() => _synth.SpeakAsyncCancel(prompt));
        _synth.SpeakAsync(prompt);
        await done.Task;
    }

    private static void Configure(SpeechSynthesizer synth, NarrationSettings s)
    {
        synth.Rate = Math.Clamp(s.Rate, -10, 10);
        synth.Volume = Math.Clamp(s.Volume, 0, 100);
        if (string.IsNullOrEmpty(s.VoiceName)) return;
        try { synth.SelectVoice(s.VoiceName); }
        catch (ArgumentException) { /* голос удалён из системы — остаётся текущий */ }
    }

    private static TimeSpan Position(Stream pcm) => TimeSpan.FromSeconds((double)pcm.Length / BytesPerSecond);

    private static void WriteSilence(Stream pcm, double seconds)
    {
        var bytes = (int)(seconds * SampleRate) * (Bits / 8) * Channels;
        if (bytes > 0) pcm.Write(new byte[bytes]);
    }

    private static void WriteTimings(string audioPath, IReadOnlyList<SlideTiming> timings)
    {
        var data = timings.Select(t => new
        {
            slide = t.Slide,
            title = t.Title,
            startSeconds = Math.Round(t.Start.TotalSeconds, 2),
            speechEndSeconds = Math.Round(t.SpeechEnd.TotalSeconds, 2),
            endSeconds = Math.Round(t.End.TotalSeconds, 2),
        });
        var json = JsonSerializer.Serialize(data, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
        File.WriteAllText(Path.ChangeExtension(audioPath, ".timings.json"), json, Encoding.UTF8);
    }

    private static void WriteSubtitles(string audioPath, IReadOnlyList<SlideTiming> timings, IReadOnlyList<string> texts)
    {
        static string Stamp(TimeSpan t) => t.ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);
        var sb = new StringBuilder("WEBVTT\n\n");
        for (var i = 0; i < timings.Count; i++)
        {
            sb.Append("slide-").Append(timings[i].Slide).Append('\n')
              .Append(Stamp(timings[i].Start)).Append(" --> ").Append(Stamp(timings[i].SpeechEnd)).Append('\n')
              .Append(texts[i]).Append("\n\n");
        }
        File.WriteAllText(Path.ChangeExtension(audioPath, ".vtt"), sb.ToString(), Encoding.UTF8);
    }
}
