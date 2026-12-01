namespace SlideVoice.Models;

/// <summary>Содержимое одного слайда, извлечённое из .pptx.</summary>
public sealed record SlideContent(
    int Number,
    string Title,
    IReadOnlyList<string> Paragraphs,
    IReadOnlyList<string> TableRows,
    IReadOnlyList<string> ImageDescriptions,
    string Notes,
    bool IsHidden)
{
    public bool HasText => Title.Length > 0 || Paragraphs.Count > 0 || TableRows.Count > 0;
}

/// <summary>Настройки озвучивания и интерфейса конкретного пользователя.</summary>
public sealed class NarrationSettings
{
    /// <summary>Нейросетевой голос по умолчанию: мягкий женский.</summary>
    public const string DefaultVoiceId = "neural:ru-RU-SvetlanaNeural";

    /// <summary>Голос: "neural:ru-RU-SvetlanaNeural" или "windows:Microsoft Irina Desktop".</summary>
    public string VoiceId { get; set; } = DefaultVoiceId;

    /// <summary>Скорость: от −10 (медленно) до +10 (быстро), 0 — обычная.</summary>
    public int Rate { get; set; } = -1;

    /// <summary>Тон: от −10 (ниже, мягче) до +10 (выше). Действует на нейросетевые голоса.</summary>
    public int Pitch { get; set; } = -2;

    /// <summary>Громкость, 0–100 %.</summary>
    public int Volume { get; set; } = 70;

    /// <summary>Пауза между слайдами, секунды.</summary>
    public double SlidePause { get; set; } = 2.0;

    /// <summary>Пауза между предложениями, секунды.</summary>
    public double SentencePause { get; set; } = 0.3;

    public bool ReadNotes { get; set; } = true;
    public bool ReadSlideNumbers { get; set; } = true;
    public bool ReadImageDescriptions { get; set; } = true;
    public bool SkipHiddenSlides { get; set; } = true;

    /// <summary>Голосовые подсказки интерфейса (кнопки, поля, сообщения).</summary>
    public bool VoiceHints { get; set; } = true;

    /// <summary>Масштаб интерфейса: 1.0, 1.2 или 1.4.</summary>
    public double UiScale { get; set; } = 1.0;

    public NarrationSettings Clone() => (NarrationSettings)MemberwiseClone();
}

/// <summary>Учётная запись. Пароль хранится только как PBKDF2-хэш с солью.</summary>
public sealed class UserAccount
{
    public string Login { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string PasswordSalt { get; set; } = "";
    public int HashIterations { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public NarrationSettings Settings { get; set; } = new();
}

/// <summary>Результат операции: успех или текст ошибки для пользователя.</summary>
public readonly record struct OperationResult(bool Success, string? Error)
{
    public static OperationResult Ok() => new(true, null);
    public static OperationResult Fail(string error) => new(false, error);
}

/// <summary>Голос для выпадающего списка.</summary>
public sealed record VoiceOption(string Id, string Title)
{
    public override string ToString() => Title;
}

/// <summary>Отметка времени начала слайда в экспортированном аудио.</summary>
public sealed record SlideTiming(int Slide, string Title, TimeSpan Start, TimeSpan SpeechEnd, TimeSpan End);

public sealed record ExportResult(string AudioPath, TimeSpan Duration, IReadOnlyList<SlideTiming> Timings);
