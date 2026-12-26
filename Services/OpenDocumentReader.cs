using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using SlideVoice.Models;

namespace SlideVoice.Services;

/// <summary>
/// Презентации OpenDocument (.odp) — формат LibreOffice Impress и «Мой Офис».
/// Файл — это ZIP-архив, текст слайдов лежит в content.xml.
/// </summary>
public static class OpenDocumentReader
{
    private static readonly XNamespace Draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    private static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    private static readonly XNamespace Pres = "urn:oasis:names:tc:opendocument:xmlns:presentation:1.0";
    private static readonly XNamespace Svg = "urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0";
    private static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";

    public static IReadOnlyList<SlideContent> Read(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var contentEntry = archive.GetEntry("content.xml")
            ?? throw new InvalidDataException("В файле нет содержимого презентации (content.xml).");

        XDocument content;
        using (var stream = contentEntry.Open()) content = XDocument.Load(stream);

        var slides = new List<SlideContent>();
        var number = 0;
        foreach (var page in content.Descendants(Draw + "page"))
        {
            number++;
            var title = "";
            var paragraphs = new List<string>();
            var tableRows = new List<string>();
            var visuals = new List<SlideVisual>();

            foreach (var frame in page.Elements().Where(e => e.Name != Pres + "notes"))
                ReadShape(frame, archive, ref title, paragraphs, tableRows, visuals);

            var notes = string.Join(" ", page.Elements(Pres + "notes")
                .SelectMany(n => n.Descendants().Where(IsParagraph))
                .Select(ParagraphText).Where(t => t.Length > 0));

            slides.Add(new SlideContent(number, title, paragraphs, tableRows, visuals, notes, false));
        }
        return slides;
    }

    private static void ReadShape(XElement shape, ZipArchive archive, ref string title,
                                  List<string> paragraphs, List<string> tableRows, List<SlideVisual> visuals)
    {
        // Таблица
        var table = shape.Descendants(Table + "table").FirstOrDefault();
        if (table is not null)
        {
            foreach (var row in table.Descendants(Table + "table-row"))
            {
                var cells = row.Elements(Table + "table-cell").Select(c => PresentationReader.Normalize(c.Value))
                    .Where(c => c.Length > 0).ToList();
                if (cells.Count > 0) tableRows.Add(string.Join(", ", cells));
            }
            return;
        }

        // Картинка
        var image = shape.Element(Draw + "image");
        if (image is not null && (string?)image.Attribute(XLink + "href") is { } href)
        {
            var alt = PresentationReader.Normalize(
                (string?)shape.Element(Svg + "desc") ?? (string?)shape.Element(Svg + "title") ?? "");
            var entry = archive.GetEntry(href.TrimStart('.', '/'));
            byte[]? data = null;
            if (entry is not null)
            {
                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                data = buffer.ToArray();
            }
            visuals.Add(new SlideVisual(VisualKind.Image, alt, data, GuessType(href)));
            return;
        }

        // Текст
        var texts = shape.Descendants().Where(IsParagraph).Select(ParagraphText).Where(t => t.Length > 0).ToList();
        if (texts.Count == 0) return;
        var isTitle = (string?)shape.Attribute(Pres + "class") is "title";
        if (isTitle && title.Length == 0) title = string.Join(" ", texts);
        else paragraphs.AddRange(texts);
    }

    private static bool IsParagraph(XElement e) => e.Name == Text + "p" || e.Name == Text + "h";

    private static string ParagraphText(XElement paragraph) => PresentationReader.Normalize(paragraph.Value);

    private static string? GuessType(string href) => Path.GetExtension(href).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        ".tif" or ".tiff" => "image/tiff",
        _ => null,
    };
}
