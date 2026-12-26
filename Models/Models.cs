namespace SlideVoice.Models;

/// <summary>Вид визуального элемента слайда.</summary>
public enum VisualKind
{
    Image,
    Chart,
    Diagram,
}

/// <summary>
/// Картинка, диаграмма или схема на слайде. Для картинок хранится само изображение,
/// чтобы распознать на нём текст, если автор не добавил описание.
/// </summary>
public sealed record SlideVisual(VisualKind Kind, string Description, byte[]? ImageData = null, string? ImageType = null)
{
    /// <summary>Текст, распознанный на картинке (заполняется после открытия презентации).</summary>
    public string RecognizedText { get; init; } = "";

    public bool IsImage => Kind == VisualKind.Image;
}

/// <summary>Содержимое одного слайда, извлечённое из презентации.</summary>
public sealed record SlideContent(
    int Number,
    string Title,
    IReadOnlyList<string> Paragraphs,
    IReadOnlyList<string> TableRows,
    IReadOnlyList<SlideVisual> Visuals,
    string Notes,
    bool IsHidden)
{
    public bool HasText => Title.Length > 0 || Paragraphs.Count > 0 || TableRows.Count > 0;

    public static SlideContent TextOnly(int number, string title, IReadOnlyList<string> paragraphs, string notes = "") =>
        new(number, title, paragraphs, Array.Empty<string>(), Array.Empty<SlideVisual>(), notes, false);
}

/// <summary>Правило словаря произношения: как читать слово.</summary>
public sealed class PronunciationRule
{
    public string Word { get; set; } = "";
    public string SayAs { get; set; } = "";

    public override string ToString() => $"{Word} — читать как «{SayAs}»";
}

/// <summary>Настройки озвучивания и интерфейса конкретного пользователя.</summary>
public sealed class NarrationSettings
{
    /// <summary>
    /// Пустая строка — голос по умолчанию: естественный голос без интернета (Piper, Ирина),
    /// а если его нет — голос из интернета.
    /// </summary>
    public const string DefaultVoiceId = "";

    /// <summary>Значение «как у презентации» для голоса подсказок.</summary>
    public const string SameAsNarration = "";

    // ----- Чтение презентации -----

    /// <summary>Голос: "piper:…" (без интернета), "neural:…" (из интернета) или "windows:…".</summary>
    public string VoiceId { get; set; } = DefaultVoiceId;

    /// <summary>Скорость: от −10 (медленно) до +10 (быстро), 0 — обычная.</summary>
    public int Rate { get; set; }

    /// <summary>Тон: от −10 (ниже, мягче) до +10 (выше). Действует на нейросетевые голоса.</summary>
    public int Pitch { get; set; } = -1;

    /// <summary>Громкость чтения, 0–100 %.</summary>
    public int Volume { get; set; } = 70;

    /// <summary>Пауза между слайдами, секунды.</summary>
    public double SlidePause { get; set; } = 2.0;

    /// <summary>Пауза между предложениями, секунды.</summary>
    public double SentencePause { get; set; } = 0.3;

    public bool ReadNotes { get; set; } = true;
    public bool ReadSlideNumbers { get; set; } = true;
    public bool SkipHiddenSlides { get; set; } = true;

    // ----- Картинки, диаграммы, схемы -----

    /// <summary>Читать описания картинок, диаграммы и схемы.</summary>
    public bool ReadImageDescriptions { get; set; } = true;

    /// <summary>Распознавать и читать текст на картинках (без интернета, средствами Windows).</summary>
    public bool ReadTextOnImages { get; set; } = true;

    /// <summary>Сообщать о картинках, у которых нет ни описания, ни текста.</summary>
    public bool MentionUnlabeledImages { get; set; } = true;

    // ----- Голосовые подсказки интерфейса -----

    /// <summary>Подсказки включены. По умолчанию выключены — включаются кнопкой в верхней панели или F4.</summary>
    public bool VoiceHints { get; set; }

    /// <summary>Голос подсказок; пустая строка — как у презентации.</summary>
    public string HintVoiceId { get; set; } = SameAsNarration;

    /// <summary>Громкость подсказок, 0–100 %.</summary>
    public int HintVolume { get; set; } = 55;

    /// <summary>Скорость подсказок, от −10 до +10.</summary>
    public int HintRate { get; set; } = 1;

    /// <summary>Называть кнопку при наведении мыши.</summary>
    public bool HintOnHover { get; set; } = true;

    /// <summary>Называть элемент при переходе клавишей Tab и стрелками.</summary>
    public bool HintOnFocus { get; set; } = true;

    /// <summary>Сообщать о действиях программы: «Презентация открыта», «Настройки сохранены», ошибки.</summary>
    public bool HintMessages { get; set; } = true;

    /// <summary>Добавлять назначение элемента («открывает настройки голоса…»), а не только название.</summary>
    public bool HintExplainPurpose { get; set; } = true;

    /// <summary>Масштаб интерфейса: от 1.0 до 2.0 (200 %).</summary>
    public double UiScale { get; set; } = 1.0;

    /// <summary>
    /// Анимация интерфейса (плавное увеличение кнопок, выезд карточек).
    /// Работает, только если анимация включена и в Windows.
    /// </summary>
    public bool Animations { get; set; } = true;

    /// <summary>Профиль уже переведён на голоса версии 2.2 (служебное поле).</summary>
    public bool MigratedToV22 { get; set; }

    /// <summary>Профиль переведён на версию 2.3: голос без интернета, подсказки выключены (служебное поле).</summary>
    public bool MigratedToV23 { get; set; }

    /// <summary>Словарь произношения: слова, которые голос читает неправильно.</summary>
    public List<PronunciationRule> Pronunciations { get; set; } = new();

    public NarrationSettings Clone()
    {
        var copy = (NarrationSettings)MemberwiseClone();
        copy.Pronunciations = (Pronunciations ?? new List<PronunciationRule>())
            .Select(r => new PronunciationRule { Word = r.Word, SayAs = r.SayAs })
            .ToList();
        return copy;
    }

    /// <summary>Настройки для синтеза подсказок: свой голос, скорость и громкость.</summary>
    public NarrationSettings ForHints()
    {
        var hints = Clone();
        if (!string.IsNullOrEmpty(HintVoiceId)) hints.VoiceId = HintVoiceId;
        hints.Rate = HintRate;
        hints.Volume = HintVolume;
        return hints;
    }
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

    /// <summary>SHA-256 ключа «Запомнить меня»; сам ключ хранится зашифрованным только на компьютере.</summary>
    public string? RememberTokenHash { get; set; }

    public NarrationSettings Settings { get; set; } = new();

    /// <summary>История озвучивания: новые записи в начале списка.</summary>
    public List<HistoryEntry> History { get; set; } = new();
}

/// <summary>Запись истории: какую презентацию и как озвучивали.</summary>
public sealed class HistoryEntry
{
    public DateTimeOffset When { get; set; } = DateTimeOffset.Now;
    public string FileName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string Action { get; set; } = "";

    public override string ToString() =>
        $"{When.LocalDateTime:d MMMM yyyy, HH:mm} — {FileName} — {Action}";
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
