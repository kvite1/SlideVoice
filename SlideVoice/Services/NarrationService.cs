using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using SlideVoice.Models;

namespace SlideVoice.Services;

/// <summary>
/// Чтение презентации вслух и экспорт в WAV. Речь синтезируется по предложениям,
/// следующие предложения готовятся заранее, пока звучит текущее, — поэтому
/// нейросетевой голос читает без задержек между фразами.
/// </summary>
public sealed class NarrationService : IDisposable
{
    private const int Prefetch = 3;
    private readonly SpeechService _speech;
    private readonly AudioPlayer _player = new();

    public NarrationService(SpeechService speech) => _speech = speech;

    public IReadOnlyList<VoiceOption> GetVoices() => _speech.GetVoices();

    /// <summary>
    /// Читает слайды с <paramref name="first"/> по <paramref name="last"/> включительно.
    /// progress получает индекс слайда в списке, который сейчас читается.
    /// </summary>
    public async Task NarrateAsync(IReadOnlyList<SlideContent> slides, int first, int last, NarrationSettings settings,
                                   IProgress<int>? progress, CancellationToken ct)
    {
        var parts = Split(slides, first, last, settings);
        var pending = new Dictionary<int, Task<AudioClip>>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            var currentSlide = -1;
            for (var k = 0; k < parts.Count; k++)
            {
                for (var j = k; j < Math.Min(parts.Count, k + Prefetch); j++)
                    if (!pending.ContainsKey(j))
                        pending[j] = _speech.SynthesizeAsync(parts[j].Text, settings, stop.Token);

                var clip = await pending[k];
                pending.Remove(k);
                if (parts[k].SlideIndex != currentSlide)
                {
                    currentSlide = parts[k].SlideIndex;
                    progress?.Report(currentSlide);
                }

                await _player.PlayAsync(clip, settings.Volume / 100.0, ct);
                var pause = parts[k].EndsSlide && k < parts.Count - 1 ? settings.SlidePause : settings.SentencePause;
                await Task.Delay(TimeSpan.FromSeconds(pause), ct);
            }
        }
        finally
        {
            stop.Cancel();   // останавливаем заранее начатый синтез
            foreach (var task in pending.Values) _ = task.ContinueWith(t => t.Exception, TaskScheduler.Default);
        }
    }

    /// <summary>Пример звучания с указанными настройками.</summary>
    public async Task PreviewAsync(NarrationSettings settings, CancellationToken ct)
    {
        var sample = SlideContent.TextOnly(1, "Пример озвучки",
            new[] { "Так будет звучать ваша презентация.", "Между предложениями слышна пауза." });
        var preview = settings.Clone();
        preview.ReadSlideNumbers = false;
        await NarrateAsync(new[] { sample }, 0, 0, preview, null, ct);
    }

    /// <summary>Произносит произвольную фразу голосом чтения (проверка словаря произношения).</summary>
    public Task SayAsync(string text, NarrationSettings settings, CancellationToken ct)
    {
        var once = settings.Clone();
        once.ReadSlideNumbers = false;
        return NarrateAsync(new[] { SlideContent.TextOnly(1, text, Array.Empty<string>()) }, 0, 0, once, null, ct);
    }

    public void Stop() => _player.Stop();

    /// <summary>
    /// Записывает озвучку в WAV. Рядом сохраняются тайминги слайдов (.timings.json)
    /// и субтитры (.vtt), чтобы аудио можно было синхронизировать со слайдами.
    /// </summary>
    public async Task<ExportResult> ExportAsync(IReadOnlyList<SlideContent> slides, NarrationSettings settings,
                                                string path, IProgress<(int Done, int Total)>? progress,
                                                CancellationToken ct)
    {
        var parts = Split(slides, 0, slides.Count - 1, settings);
        var samples = new List<float>(AudioClip.SampleRate * 60);
        var timings = new List<SlideTiming>();
        var texts = new List<string>();
        TimeSpan Now() => TimeSpan.FromSeconds((double)samples.Count / AudioClip.SampleRate);

        var slideStart = TimeSpan.Zero;
        for (var k = 0; k < parts.Count; k++)
        {
            ct.ThrowIfCancellationRequested();
            var part = parts[k];
            if (k == 0 || parts[k - 1].SlideIndex != part.SlideIndex)
            {
                slideStart = Now();
                progress?.Report((part.SlideIndex, slides.Count));
            }

            var clip = await _speech.SynthesizeAsync(part.Text, settings, ct);
            samples.AddRange(clip.Samples);
            AddSilence(samples, settings.SentencePause);

            if (part.EndsSlide)
            {
                var speechEnd = Now();
                if (part.SlideIndex < slides.Count - 1) AddSilence(samples, settings.SlidePause);
                var slide = slides[part.SlideIndex];
                timings.Add(new SlideTiming(slide.Number, slide.Title, slideStart, speechEnd, Now()));
                texts.Add(SpeechText.Compose(slide, slides.Count, settings));
            }
        }

        progress?.Report((slides.Count, slides.Count));
        await Task.Run(() =>
        {
            WaveFile.Write(path, ToPcm16(samples), AudioClip.SampleRate, 16, 1);
            WriteTimings(path, timings);
            WriteSubtitles(path, timings, texts);
        }, ct);
        return new ExportResult(path, Now(), timings);
    }

    public void Dispose() => _player.Dispose();

    // ----------------------------------------------------------------------

    private sealed record Part(int SlideIndex, string Text, bool EndsSlide);

    private static List<Part> Split(IReadOnlyList<SlideContent> slides, int first, int last, NarrationSettings settings)
    {
        var parts = new List<Part>();
        for (var i = Math.Max(0, first); i <= Math.Min(last, slides.Count - 1); i++)
        {
            var sentences = SpeechText.Sentences(SpeechText.Compose(slides[i], slides.Count, settings));
            for (var j = 0; j < sentences.Count; j++)
                parts.Add(new Part(i, sentences[j], j == sentences.Count - 1));
        }
        return parts;
    }

    private static void AddSilence(List<float> samples, double seconds)
    {
        var count = (int)(seconds * AudioClip.SampleRate);
        for (var i = 0; i < count; i++) samples.Add(0f);
    }

    private static byte[] ToPcm16(List<float> samples)
    {
        var bytes = new byte[samples.Count * 2];
        for (var i = 0; i < samples.Count; i++)
        {
            var value = (short)Math.Clamp(samples[i] * 32767f, short.MinValue, short.MaxValue);
            bytes[i * 2] = (byte)value;
            bytes[i * 2 + 1] = (byte)(value >> 8);
        }
        return bytes;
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
