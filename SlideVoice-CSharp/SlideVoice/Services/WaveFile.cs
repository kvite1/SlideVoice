using System.IO;
using System.Text;

namespace SlideVoice.Services;

/// <summary>Запись PCM-данных в WAV-файл (заголовок RIFF пишется вручную).</summary>
public static class WaveFile
{
    public static void Write(string path, ReadOnlySpan<byte> pcm, int sampleRate, short bitsPerSample, short channels)
    {
        var blockAlign = (short)(channels * bitsPerSample / 8);
        var byteRate = sampleRate * blockAlign;

        // Пишем во временный файл и подменяем — так не останется «битого» WAV при ошибке
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
        using (var w = new BinaryWriter(stream, Encoding.ASCII))
        {
            w.Write("RIFF"u8);
            w.Write(36 + pcm.Length);
            w.Write("WAVE"u8);
            w.Write("fmt "u8);
            w.Write(16);                 // размер блока fmt
            w.Write((short)1);           // PCM
            w.Write(channels);
            w.Write(sampleRate);
            w.Write(byteRate);
            w.Write(blockAlign);
            w.Write(bitsPerSample);
            w.Write("data"u8);
            w.Write(pcm.Length);
            w.Write(pcm);
        }
        File.Move(temp, path, overwrite: true);
    }
}
