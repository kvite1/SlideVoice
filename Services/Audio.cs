using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SlideVoice.Services;

/// <summary>
/// Готовый к воспроизведению фрагмент речи: моно, 24 кГц, значения от −1 до 1.
/// Оба движка (нейросетевой и голос Windows) отдают звук в этом формате,
/// поэтому фрагменты можно склеивать при экспорте без перекодирования.
/// </summary>
public sealed class AudioClip
{
    public const int SampleRate = 24000;

    public AudioClip(float[] samples) => Samples = samples;

    public float[] Samples { get; }
    public TimeSpan Duration => TimeSpan.FromSeconds((double)Samples.Length / SampleRate);

    public static AudioClip FromMp3(byte[] mp3)
    {
        try
        {
            using var reader = new Mp3FileReader(new MemoryStream(mp3));
            return new AudioClip(Decode(reader.ToSampleProvider()));
        }
        catch (Exception ex)
        {
            // В некоторых сборках Windows нет MP3-кодека ACM — пробуем Media Foundation
            Log.Error("MP3 через ACM", ex);
            var temp = Path.Combine(Path.GetTempPath(), $"slidevoice-{Guid.NewGuid():N}.mp3");
            File.WriteAllBytes(temp, mp3);
            try
            {
                using var reader = new MediaFoundationReader(temp);
                return new AudioClip(Decode(reader.ToSampleProvider()));
            }
            finally
            {
                try { File.Delete(temp); } catch (IOException) { }
            }
        }
    }

    /// <summary>WAV любого формата (так отдаёт звук Piper).</summary>
    public static AudioClip FromWav(byte[] wav)
    {
        using var reader = new WaveFileReader(new MemoryStream(wav));
        return new AudioClip(Decode(reader.ToSampleProvider()));
    }

    /// <summary>16-битный PCM моно с любой частотой (так отдаёт звук Piper) — приводится к 24 кГц.</summary>
    public static AudioClip FromPcm16(byte[] pcm, int sampleRate)
    {
        if (sampleRate == SampleRate) return FromPcm16(pcm);
        var source = new RawSourceWaveStream(new MemoryStream(pcm), new WaveFormat(sampleRate, 16, 1));
        return new AudioClip(Decode(source.ToSampleProvider()));
    }

    /// <summary>16-битный PCM моно 24 кГц (так пишет синтезатор Windows).</summary>
    public static AudioClip FromPcm16(byte[] pcm)
    {
        var samples = new float[pcm.Length / 2];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = BitConverter.ToInt16(pcm, i * 2) / 32768f;
        return new AudioClip(samples);
    }

    private static float[] Decode(ISampleProvider source)
    {
        if (source.WaveFormat.Channels == 2) source = new StereoToMonoSampleProvider(source);
        if (source.WaveFormat.SampleRate != SampleRate) source = new WdlResamplingSampleProvider(source, SampleRate);

        var result = new List<float>(SampleRate * 4);
        var buffer = new float[SampleRate];
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            for (var i = 0; i < read; i++) result.Add(buffer[i]);
        return result.ToArray();
    }
}

/// <summary>Источник звука для NAudio поверх массива отсчётов.</summary>
internal sealed class ClipSampleProvider : ISampleProvider
{
    private readonly float[] _samples;
    private int _position;

    public ClipSampleProvider(AudioClip clip)
    {
        _samples = clip.Samples;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(AudioClip.SampleRate, 1);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(float[] buffer, int offset, int count)
    {
        var n = Math.Min(count, _samples.Length - _position);
        if (n <= 0) return 0;
        Array.Copy(_samples, _position, buffer, offset, n);
        _position += n;
        return n;
    }
}

/// <summary>Проигрывает фрагменты по одному; воспроизведение можно прервать в любой момент.</summary>
public sealed class AudioPlayer : IDisposable
{
    private WaveOutEvent? _output;

    public async Task PlayAsync(AudioClip clip, double volume, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Stop();
        if (clip.Samples.Length == 0) return;

        var provider = new VolumeSampleProvider(new ClipSampleProvider(clip))
        {
            Volume = (float)Math.Clamp(volume, 0, 1),
        };
        var output = new WaveOutEvent { DesiredLatency = 150 };
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, e) =>
        {
            if (e.Exception is not null) finished.TrySetException(e.Exception);
            else finished.TrySetResult();
        };
        output.Init(provider, convertTo16Bit: true);   // 16 бит поддерживает любая звуковая карта
        _output = output;
        output.Play();

        try
        {
            using (ct.Register(() => finished.TrySetCanceled(ct)))
                await finished.Task;
        }
        finally
        {
            if (ReferenceEquals(_output, output)) _output = null;
            output.Stop();
            output.Dispose();
        }
    }

    public void Stop()
    {
        var output = _output;
        _output = null;
        output?.Stop();
    }

    public void Dispose() => Stop();
}
