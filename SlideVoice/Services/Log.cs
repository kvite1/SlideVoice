using System.IO;

namespace SlideVoice.Services;

/// <summary>
/// Журнал ошибок: %LOCALAPPDATA%\SlideVoice\slidevoice.log.
/// Нужен, чтобы понять причину, если звук не воспроизводится.
/// </summary>
public static class Log
{
    private static readonly object Sync = new();

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SlideVoice", "slidevoice.log");

    public static void Info(string message) => Write(message);

    public static void Error(string where, Exception ex) =>
        Write($"ОШИБКА [{where}] {ex.GetType().Name}: {ex.Message}");

    private static void Write(string line)
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 1_000_000) info.Delete();   // не даём журналу разрастаться
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}");
            }
        }
        catch (Exception)
        {
            // Журнал не должен мешать работе программы
        }
    }
}
