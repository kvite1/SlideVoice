using SlideVoice.Models;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace SlideVoice.Services;

/// <summary>
/// Презентации, сохранённые в PDF: каждая страница — слайд. Первая строка страницы
/// считается заголовком. Картинки со страницы передаются на распознавание текста.
/// </summary>
public static class PdfReader
{
    private const int MaxImagesPerPage = 6;
    private const int MinImageSide = 80;   // значки и линии не считаем картинками

    public static IReadOnlyList<SlideContent> Read(string path)
    {
        using var document = PdfDocument.Open(path);
        var slides = new List<SlideContent>();
        foreach (var page in document.GetPages())
        {
            var lines = Lines(page);
            var title = lines.FirstOrDefault() ?? "";
            var paragraphs = lines.Skip(1).ToList();
            slides.Add(new SlideContent(page.Number, title, paragraphs, Array.Empty<string>(),
                                        Images(page), "", false));
        }
        return slides;
    }

    /// <summary>Собирает слова в строки по вертикальному положению.</summary>
    private static List<string> Lines(Page page)
    {
        var words = page.GetWords()
            .OrderByDescending(w => Math.Round(w.BoundingBox.Bottom))
            .ThenBy(w => w.BoundingBox.Left)
            .ToList();

        var lines = new List<string>();
        var current = new List<string>();
        double? lineBottom = null;
        foreach (var word in words)
        {
            var tolerance = Math.Max(2, word.BoundingBox.Height * 0.5);
            if (lineBottom is { } bottom && Math.Abs(word.BoundingBox.Bottom - bottom) > tolerance)
            {
                lines.Add(string.Join(" ", current));
                current.Clear();
            }
            current.Add(word.Text);
            lineBottom = word.BoundingBox.Bottom;
        }
        if (current.Count > 0) lines.Add(string.Join(" ", current));
        return lines.Select(PresentationReader.Normalize).Where(l => l.Length > 0).ToList();
    }

    private static IReadOnlyList<SlideVisual> Images(Page page)
    {
        var visuals = new List<SlideVisual>();
        try
        {
            foreach (var image in page.GetImages())
            {
                if (visuals.Count >= MaxImagesPerPage) break;
                if (image.WidthInSamples < MinImageSide || image.HeightInSamples < MinImageSide) continue;
                if (image.TryGetPng(out var png))
                    visuals.Add(new SlideVisual(VisualKind.Image, "", png, "image/png"));
                else
                    visuals.Add(new SlideVisual(VisualKind.Image, ""));
            }
        }
        catch (Exception ex)
        {
            Log.Error("Картинки PDF", ex);
        }
        return visuals;
    }
}
