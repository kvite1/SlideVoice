using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using SlideVoice.Models;

namespace SlideVoice.Services;

/// <summary>
/// Учётные записи хранятся локально в %APPDATA%\SlideVoice\accounts.json.
/// Пароли — PBKDF2-SHA256 (210 000 итераций, соль 16 байт), сравнение за постоянное время.
/// </summary>
public sealed partial class AccountService
{
    private const int Iterations = 210_000;
    private const int SaltSize = 16;
    private const int HashSize = 32;
    private const int MinPasswordLength = 8;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private const string OldDefaultVoice = "neural:ru-RU-SvetlanaNeural";
    private const int HistoryLimit = 300;

    private readonly string _path;
    private readonly string _devicePath;
    private readonly List<UserAccount> _accounts;

    public AccountService(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SlideVoice", "accounts.json");
        _devicePath = Path.Combine(Path.GetDirectoryName(_path)!, "device-settings.json");
        _accounts = Load();
        if (MigrateSettings()) Save();
    }

    /// <summary>Регистрация: имя, логин и пароль. Почту можно указать позже в профиле.</summary>
    public OperationResult Register(string displayName, string login, string password, string repeat)
    {
        login = login.Trim();
        var error = ValidateName(displayName) ?? ValidateLogin(login) ?? ValidatePassword(password, repeat);
        if (error is not null) return OperationResult.Fail(error);
        if (Find(login) is not null) return OperationResult.Fail("Такой логин уже занят. Придумайте другой.");

        var account = new UserAccount
        {
            Login = login,
            DisplayName = displayName.Trim(),
            Settings = LoadDeviceSettings(),
        };
        SetPassword(account, password);
        _accounts.Add(account);
        Save();
        return OperationResult.Ok();
    }

    public UserAccount? Authenticate(string login, string password)
    {
        var account = Find(login.Trim());
        return account is not null && Verify(account, password) ? account : null;
    }

    public OperationResult UpdateProfile(UserAccount account, string displayName, string login, string email)
    {
        login = login.Trim();
        var error = ValidateName(displayName) ?? ValidateLogin(login) ?? ValidateEmail(email);
        if (error is not null) return OperationResult.Fail(error);
        var owner = Find(login);
        if (owner is not null && !ReferenceEquals(owner, account))
            return OperationResult.Fail("Такой логин уже занят.");

        account.DisplayName = displayName.Trim();
        account.Login = login;
        account.Email = email.Trim();
        Save();
        return OperationResult.Ok();
    }

    public OperationResult ChangePassword(UserAccount account, string current, string next, string repeat)
    {
        if (!Verify(account, current)) return OperationResult.Fail("Текущий пароль введён неверно.");
        var error = ValidatePassword(next, repeat);
        if (error is not null) return OperationResult.Fail(error);
        if (Verify(account, next)) return OperationResult.Fail("Новый пароль совпадает с текущим.");
        SetPassword(account, next);
        Save();
        return OperationResult.Ok();
    }

    public void SaveSettings(UserAccount account, NarrationSettings settings)
    {
        account.Settings = settings.Clone();
        Save();
        SaveDeviceSettings(settings);
    }

    /// <summary>
    /// Настройки этого компьютера: действуют на экранах до входа (заставка, вход, регистрация),
    /// чтобы выключенные подсказки не включались снова после перезапуска.
    /// </summary>
    public NarrationSettings LoadDeviceSettings()
    {
        try
        {
            if (File.Exists(_devicePath))
            {
                var settings = JsonSerializer.Deserialize<NarrationSettings>(File.ReadAllText(_devicePath), JsonOptions) ?? Fresh();
                MigrateToV23(settings);
                return settings;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Error("Настройки устройства", ex);
        }
        return Fresh();
    }

    /// <summary>Новые настройки уже соответствуют текущей версии — переводить их не нужно.</summary>
    private static NarrationSettings Fresh() => new() { MigratedToV22 = true, MigratedToV23 = true };

    public void SaveDeviceSettings(NarrationSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_devicePath)!);
            File.WriteAllText(_devicePath, JsonSerializer.Serialize(settings, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Настройки устройства", ex);
        }
    }

    /// <summary>Профили из прошлых версий переводятся на новые значения по умолчанию.</summary>
    private bool MigrateSettings()
    {
        var changed = false;
        foreach (var account in _accounts)
        {
            account.History ??= new List<HistoryEntry>();
            var s = account.Settings ??= new NarrationSettings();
            if (!s.MigratedToV22)
            {
                if (s.VoiceId is null or OldDefaultVoice) s.VoiceId = NarrationSettings.DefaultVoiceId;
                s.MigratedToV22 = true;
                changed = true;
            }
            changed |= MigrateToV23(s);
        }
        return changed;
    }

    /// <summary>
    /// Версия 2.3: голоса из интернета у многих не работают — переходим на голос без интернета;
    /// подсказки по умолчанию выключены и включаются только кнопкой.
    /// </summary>
    private static bool MigrateToV23(NarrationSettings s)
    {
        if (s.MigratedToV23) return false;
        if (s.VoiceId?.StartsWith("neural:", StringComparison.Ordinal) != false) s.VoiceId = NarrationSettings.DefaultVoiceId;
        if (s.HintVoiceId?.StartsWith("neural:", StringComparison.Ordinal) != false) s.HintVoiceId = NarrationSettings.SameAsNarration;
        s.VoiceHints = false;
        s.MigratedToV23 = true;
        return true;
    }

    // ----- «Запомнить меня» ---------------------------------------------------

    /// <summary>Создаёт новый ключ входа; в профиле сохраняется только его хэш.</summary>
    public string CreateRememberToken(UserAccount account)
    {
        var token = RandomNumberGenerator.GetBytes(32);
        account.RememberTokenHash = Convert.ToBase64String(SHA256.HashData(token));
        Save();
        return Convert.ToBase64String(token);
    }

    /// <summary>Профиль, которому принадлежит ключ, или null (ключ отозван или повреждён).</summary>
    public UserAccount? FindByRememberToken(string token)
    {
        byte[] hash;
        try { hash = SHA256.HashData(Convert.FromBase64String(token)); }
        catch (FormatException) { return null; }

        return _accounts.FirstOrDefault(a =>
        {
            if (string.IsNullOrEmpty(a.RememberTokenHash)) return false;
            try { return CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(a.RememberTokenHash), hash); }
            catch (FormatException) { return false; }
        });
    }

    /// <summary>Отзывает ключ «Запомнить меня» (кнопка «Выйти»).</summary>
    public void Forget(UserAccount account)
    {
        if (account.RememberTokenHash is null) return;
        account.RememberTokenHash = null;
        Save();
    }

    // ----- история озвучивания ------------------------------------------------

    public void AddHistory(UserAccount account, string filePath, string action)
    {
        account.History.Insert(0, new HistoryEntry
        {
            FilePath = filePath,
            FileName = Path.GetFileName(filePath),
            Action = action,
        });
        if (account.History.Count > HistoryLimit)
            account.History.RemoveRange(HistoryLimit, account.History.Count - HistoryLimit);
        Save();
    }

    public void ClearHistory(UserAccount account)
    {
        account.History.Clear();
        Save();
    }

    // ----- пароли ---------------------------------------------------------

    private static void SetPassword(UserAccount account, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashSize);
        account.PasswordSalt = Convert.ToBase64String(salt);
        account.PasswordHash = Convert.ToBase64String(hash);
        account.HashIterations = Iterations;
    }

    private static bool Verify(UserAccount account, string password)
    {
        try
        {
            var salt = Convert.FromBase64String(account.PasswordSalt);
            var expected = Convert.FromBase64String(account.PasswordHash);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, account.HashIterations,
                                                   HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    // ----- проверки ввода ---------------------------------------------------

    private static string? ValidateName(string name) =>
        string.IsNullOrWhiteSpace(name) ? "Введите имя." :
        name.Trim().Length > 60 ? "Имя слишком длинное — не больше 60 символов." : null;

    private static string? ValidateLogin(string login) =>
        LoginPattern().IsMatch(login) ? null
            : "Логин: от 3 до 32 символов — латинские буквы, цифры, точка, дефис или подчёркивание.";

    /// <summary>Почта необязательна; если указана — проверяем формат.</summary>
    private static string? ValidateEmail(string email) =>
        string.IsNullOrWhiteSpace(email) || EmailPattern().IsMatch(email.Trim())
            ? null : "Проверьте адрес электронной почты или оставьте поле пустым.";

    private static string? ValidatePassword(string password, string repeat)
    {
        if (password.Length < MinPasswordLength)
            return $"Пароль должен быть не короче {MinPasswordLength} символов.";
        if (!password.Any(char.IsLetter) || !password.Any(char.IsDigit))
            return "В пароле должны быть и буквы, и цифры.";
        return password == repeat ? null : "Пароли не совпадают.";
    }

    [GeneratedRegex(@"^[A-Za-z0-9._-]{3,32}$")]
    private static partial Regex LoginPattern();

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailPattern();

    // ----- хранение -------------------------------------------------------

    private UserAccount? Find(string login) =>
        _accounts.FirstOrDefault(a => string.Equals(a.Login, login, StringComparison.OrdinalIgnoreCase));

    private List<UserAccount> Load()
    {
        try
        {
            if (!File.Exists(_path)) return new();
            return JsonSerializer.Deserialize<List<UserAccount>>(File.ReadAllText(_path), JsonOptions) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Повреждённый файл не удаляем — сохраняем копию, чтобы данные можно было восстановить
            TryBackupCorrupted();
            return new();
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_accounts, JsonOptions));
        File.Move(temp, _path, overwrite: true);   // атомарная замена файла
    }

    private void TryBackupCorrupted()
    {
        try
        {
            if (File.Exists(_path))
                File.Copy(_path, _path + $".broken-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true);
        }
        catch (IOException) { }
    }
}
