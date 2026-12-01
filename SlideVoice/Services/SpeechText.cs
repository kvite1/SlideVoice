using System.Text;
using System.Text.RegularExpressions;
using SlideVoice.Models;

namespace SlideVoice.Services;

/// <summary>Собирает из слайда текст для произнесения и делит его на предложения.</summary>
public static partial class SpeechText
{
    public static string Compose(SlideContent slide, int total, NarrationSettings settings)
    {
        var sb = new StringBuilder();
        void Add(string text)
        {
            text = text.Trim();
            if (text.Length == 0) return;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(text);
            if (!".!?…:;".Contains(text[^1])) sb.Append('.');
        }

        if (settings.ReadSlideNumbers) Add($"Слайд {slide.Number} из {total}");
        Add(slide.Title);
        foreach (var p in slide.Paragraphs) Add(p);
        if (slide.TableRows.Count > 0)
        {
            Add("Таблица");
            for (var i = 0; i < slide.TableRows.Count; i++) Add($"Строка {i + 1}: {slide.TableRows[i]}");
        }
        if (settings.ReadImageDescriptions)
            foreach (var d in slide.ImageDescriptions) Add($"Изображение: {d}");
        if (settings.ReadNotes && slide.Notes.Length > 0) Add($"Заметки докладчика. {slide.Notes}");
        if (!slide.HasText) Add("На этом слайде нет текста");
        return sb.ToString();
    }

    /// <summary>Текст слайда для показа на экране.</summary>
    public static string Display(SlideContent slide)
    {
        var sb = new StringBuilder();
        if (slide.Title.Length > 0) sb.AppendLine(slide.Title).AppendLine();
        foreach (var p in slide.Paragraphs) sb.AppendLine(p);
        if (slide.TableRows.Count > 0)
        {
            sb.AppendLine().AppendLine("Таблица:");
            foreach (var r in slide.TableRows) sb.AppendLine("  " + r);
        }
        foreach (var d in slide.ImageDescriptions) sb.AppendLine().AppendLine("Изображение: " + d);
        if (slide.Notes.Length > 0) sb.AppendLine().AppendLine("Заметки докладчика:").AppendLine(slide.Notes);
        var text = sb.ToString().Trim();
        return text.Length > 0 ? text : "На этом слайде нет текста.";
    }

    public static IReadOnlyList<string> Sentences(string text) =>
        SentenceBoundary().Split(text)
            .Select(s => s.Trim())
            .Where(s => s.Trim('.', ' ').Length > 0)
            .ToList();

    [GeneratedRegex(@"(?<=[.!?…])\s+")]
    private static partial Regex SentenceBoundary();
}
