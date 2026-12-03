using System.Text;
using System.Text.RegularExpressions;
using SlideVoice.Models;

namespace SlideVoice.Services;

/// <summary>
/// Готовит текст к чтению вслух: синтезатор правильно произносит обычные русские слова,
/// но ошибается на сокращениях, символах, английских словах и аббревиатурах.
/// Порядок: словарь пользователя → встроенный словарь → сокращения и символы → аббревиатуры.
/// </summary>
public static partial class TextNormalizer
{
    /// <summary>Английские и «компьютерные» слова, которые часто встречаются в презентациях.</summary>
    private static readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PowerPoint"] = "пауэр поинт", ["Microsoft"] = "майкрософт", ["Windows"] = "виндоус",
        ["Word"] = "ворд", ["Excel"] = "эксель", ["Office"] = "офис", ["Outlook"] = "аутлук",
        ["Google"] = "гугл", ["YouTube"] = "ютуб", ["Yandex"] = "яндекс", ["Telegram"] = "телеграм",
        ["WhatsApp"] = "вотсап", ["VK"] = "вэ ка", ["Apple"] = "эпл", ["iPhone"] = "айфон",
        ["Android"] = "андроид", ["Python"] = "пайтон", ["Java"] = "джава", ["JavaScript"] = "джаваскрипт",
        ["online"] = "онлайн", ["offline"] = "офлайн", ["email"] = "имейл", ["e-mail"] = "имейл",
        ["Wi-Fi"] = "вай фай", ["WiFi"] = "вай фай", ["Bluetooth"] = "блютус", ["OK"] = "окей",
        ["SlideVoice"] = "слайд войс", ["Piper"] = "пайпер", ["ChatGPT"] = "чат джи пи ти",
        ["GPT"] = "джи пи ти", ["AI"] = "эй ай", ["IT"] = "ай ти", ["PDF"] = "пэ дэ эф",
        ["USB"] = "ю эс би", ["URL"] = "ю эр эл", ["vs"] = "против", ["etc"] = "и так далее",
        ["ИИ"] = "и и", ["ПК"] = "пэ ка", ["РФ"] = "эр эф", ["СМИ"] = "сми", ["ООО"] = "о о о",
    };

    /// <summary>Сокращения: «т.е.», «т.д.», «руб.» и т. п.</summary>
    private static readonly (Regex Pattern, string Replacement)[] Abbreviations =
    {
        (new Regex(@"\bт\.\s?е\.", RegexOptions.IgnoreCase), "то есть"),
        (new Regex(@"\bт\.\s?д\.", RegexOptions.IgnoreCase), "так далее"),
        (new Regex(@"\bт\.\s?п\.", RegexOptions.IgnoreCase), "тому подобное"),
        (new Regex(@"\bт\.\s?к\.", RegexOptions.IgnoreCase), "так как"),
        (new Regex(@"\bи\s?др\.", RegexOptions.IgnoreCase), "и другие"),
        (new Regex(@"\bнапр\.", RegexOptions.IgnoreCase), "например"),
        (new Regex(@"(?<=\d)\s?гг\.", RegexOptions.IgnoreCase), " годы"),
        (new Regex(@"(?<=\d)\s?г\.", RegexOptions.IgnoreCase), " год"),
        (new Regex(@"(?<=\d)\s?руб\.?", RegexOptions.IgnoreCase), " рублей"),
        (new Regex(@"(?<=\d)\s?тыс\.?", RegexOptions.IgnoreCase), " тысяч"),
        (new Regex(@"(?<=\d)\s?млн\.?", RegexOptions.IgnoreCase), " миллионов"),
        (new Regex(@"(?<=\d)\s?млрд\.?", RegexOptions.IgnoreCase), " миллиардов"),
        (new Regex(@"(?<=\d)\s?кг\b", RegexOptions.IgnoreCase), " килограмм"),
        (new Regex(@"(?<=\d)\s?км\b", RegexOptions.IgnoreCase), " километров"),
        (new Regex(@"(?<=\d)\s?см\b", RegexOptions.IgnoreCase), " сантиметров"),
        (new Regex(@"(?<=\d)\s?мм\b", RegexOptions.IgnoreCase), " миллиметров"),
        (new Regex(@"(?<=\d)\s?ч\.(?=\s|$)", RegexOptions.IgnoreCase), " часов"),
        (new Regex(@"(?<=\d)\s?мин\.?", RegexOptions.IgnoreCase), " минут"),
        (new Regex(@"(?<=\d)\s?шт\.?", RegexOptions.IgnoreCase), " штук"),
        (new Regex(@"\bсм\.", RegexOptions.IgnoreCase), "смотрите"),   // после «5 см» — это сантиметры
        // «3 млн руб.», «10 тыс. руб.» — после слов, а не цифр
        (new Regex(@"\bруб\.", RegexOptions.IgnoreCase), "рублей"),
        (new Regex(@"\bтыс\.", RegexOptions.IgnoreCase), "тысяч"),
        (new Regex(@"\bкоп\.", RegexOptions.IgnoreCase), "копеек"),
    };

    /// <summary>Символы, которые синтезатор пропускает или читает неверно.</summary>
    private static readonly (string Symbol, string Replacement)[] Symbols =
    {
        ("%", " процентов"), ("‰", " промилле"), ("°C", " градусов Цельсия"), ("°", " градусов"),
        ("№", " номер "), ("§", " параграф "), ("&", " и "), ("+", " плюс "), ("=", " равно "),
        ("≈", " примерно "), ("≠", " не равно "), ("≤", " меньше или равно "), ("≥", " больше или равно "),
        ("<", " меньше "), (">", " больше "), ("$", " долларов"), ("€", " евро"), ("₽", " рублей"),
        ("→", ", "), ("←", ", "), ("—", ", "), ("–", ", "), ("…", "."), ("/", " "), ("\\", " "),
        ("•", ". "), ("▪", ". "), ("►", ". "), ("✓", ". "), ("✔", ". "), ("*", " "), ("#", " "),
        ("_", " "), ("|", ", "), ("«", ""), ("»", ""), ("\"", ""), ("“", ""), ("”", ""),
    };

    private static readonly Dictionary<char, string> LatinLetters = new()
    {
        ['A'] = "эй", ['B'] = "би", ['C'] = "си", ['D'] = "ди", ['E'] = "и", ['F'] = "эф", ['G'] = "джи",
        ['H'] = "эйч", ['I'] = "ай", ['J'] = "джей", ['K'] = "кей", ['L'] = "эл", ['M'] = "эм", ['N'] = "эн",
        ['O'] = "оу", ['P'] = "пи", ['Q'] = "кью", ['R'] = "ар", ['S'] = "эс", ['T'] = "ти", ['U'] = "ю",
        ['V'] = "ви", ['W'] = "дабл ю", ['X'] = "экс", ['Y'] = "уай", ['Z'] = "зед",
    };

    private static readonly Dictionary<char, string> CyrillicLetters = new()
    {
        ['Б'] = "бэ", ['В'] = "вэ", ['Г'] = "гэ", ['Д'] = "дэ", ['Ж'] = "жэ", ['З'] = "зэ", ['К'] = "ка",
        ['Л'] = "эль", ['М'] = "эм", ['Н'] = "эн", ['П'] = "пэ", ['Р'] = "эр", ['С'] = "эс", ['Т'] = "тэ",
        ['Ф'] = "эф", ['Х'] = "ха", ['Ц'] = "цэ", ['Ч'] = "чэ", ['Ш'] = "ша", ['Щ'] = "ща",
    };

    public static string Normalize(string text, IReadOnlyList<PronunciationRule>? userRules)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;

        // 1. Словарь пользователя — главнее всего
        if (userRules is not null)
            foreach (var rule in userRules.Where(r => r.Word.Trim().Length > 0))
                text = ReplaceWord(text, rule.Word.Trim(), rule.SayAs);

        // 2. Ссылки и адреса почты не читаем по буквам
        text = UrlPattern().Replace(text, " ссылка ");
        text = EmailPattern().Replace(text, " адрес почты ");

        // 3. Встроенный словарь слов
        text = WordPattern().Replace(text, m => Words.TryGetValue(m.Value, out var say) ? say : m.Value);

        // 4. Сокращения и символы
        foreach (var (pattern, replacement) in Abbreviations) text = pattern.Replace(text, replacement);
        text = DecimalPattern().Replace(text, m => $"{m.Groups[1].Value} целых {m.Groups[2].Value}");
        foreach (var (symbol, replacement) in Symbols) text = text.Replace(symbol, replacement);

        // 5. Аббревиатуры без гласных читаются по буквам: «ПК» → «пэ ка», «HTML» → «эйч ти эм эл»
        text = AbbreviationPattern().Replace(text, m => SpellOut(m.Value) ?? m.Value);

        return SpacesPattern().Replace(text, " ").Trim();
    }

    private static string ReplaceWord(string text, string word, string sayAs) =>
        Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(word)}(?![\p{{L}}\p{{N}}])",
                      sayAs.Replace("$", "$$"), RegexOptions.IgnoreCase);

    /// <summary>Аббревиатура по буквам, если в ней нет гласных (НАТО, ВУЗ читаются словом).</summary>
    private static string? SpellOut(string abbreviation)
    {
        var hasVowel = abbreviation.Any(c => "АЕЁИОУЫЭЮЯAEIOUY".Contains(c));
        var isLatin = abbreviation.All(c => c < 128);
        // Русские слова с гласными (НАТО, ВУЗ, МЫ) — словом; латиница до 3 букв (IT, API, UX) — по буквам
        if (hasVowel && !(isLatin && abbreviation.Length <= 3)) return null;
        var parts = new List<string>();
        foreach (var c in abbreviation)
        {
            if (LatinLetters.TryGetValue(c, out var latin)) parts.Add(latin);
            else if (CyrillicLetters.TryGetValue(c, out var cyr)) parts.Add(cyr);
            else parts.Add(c.ToString().ToLowerInvariant());
        }
        return string.Join(" ", parts);
    }

    [GeneratedRegex(@"\b(?:https?://|www\.)\S+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"\b[\w.+-]+@[\w-]+\.[\w.]+\b")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"[\p{L}][\p{L}\-]*[\p{L}]|[\p{L}]")]
    private static partial Regex WordPattern();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])([A-ZА-ЯЁ]{2,5})(?![\p{L}\p{N}])")]
    private static partial Regex AbbreviationPattern();

    [GeneratedRegex(@"(\d+),(\d{1,2})(?!\d)")]
    private static partial Regex DecimalPattern();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex SpacesPattern();
}
