using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SlideVoice.Services;

/// <summary>
/// «Запомнить меня»: ключ входа хранится в %LOCALAPPDATA%\SlideVoice\session.dat,
/// зашифрованный Windows (DPAPI) для текущего пользователя Windows. Скопированный
/// на другой компьютер или в другую учётную запись файл расшифровать нельзя.
/// Пароль не хранится — только случайный ключ, который можно отозвать кнопкой «Выйти».
/// </summary>
public static class SessionStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SlideVoice.Session.v1");

    private static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SlideVoice", "session.dat");

    public static void Save(string token)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(FilePath, data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Log.Error("Сохранение входа", ex);
        }
    }

    public static string? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var data = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Log.Error("Чтение сохранённого входа", ex);
            Clear();
            return null;
        }
    }

    public static void Clear()
    {
        try { File.Delete(FilePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Удаление входа", ex); }
    }
}
