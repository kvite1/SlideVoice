using System.IO;
using DocumentFormat.OpenXml.Packaging;
using SlideVoice.Models;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace SlideVoice.Services;

/// <summary>
/// Извлекает текст из презентации PowerPoint через Open XML SDK —
/// PowerPoint на компьютере для этого не нужен.
/// </summary>
public static class PresentationReader
{
    public static IReadOnlyList<SlideContent> Read(string path)
    {
        using var document = PresentationDocument.Open(path, isEditable: false);
        var presentationPart = document.PresentationPart
            ?? throw new InvalidDataException("Файл не похож на презентацию PowerPoint.");

        var slideIds = presentationPart.Presentation.SlideIdList?.Elements<P.SlideId>()
                       ?? Enumerable.Empty<P.SlideId>();

        var slides = new List<SlideContent>();
        var number = 0;
        foreach (var slideId in slideIds)
        {
            number++;
            if (slideId.RelationshipId?.Value is not { } relId) continue;
            if (presentationPart.GetPartById(relId) is not SlidePart slidePart) continue;
            slides.Add(ReadSlide(slidePart, number));
        }
        return slides;
    }

    private static SlideContent ReadSlide(SlidePart part, int number)
    {
        var slide = part.Slide;
        var isHidden = slide.Show?.Value == false;
        var title = "";
        var paragraphs = new List<string>();

        foreach (var shape in slide.Descendants<P.Shape>())
        {
            var text = ParagraphsOf(shape.TextBody).ToList();
            if (text.Count == 0) continue;

            if (title.Length == 0 && IsTitle(shape))
                title = string.Join(" ", text);
            else
                paragraphs.AddRange(text);
        }

        var tableRows = new List<string>();
        foreach (var table in slide.Descendants<A.Table>())
        {
            foreach (var row in table.Elements<A.TableRow>())
            {
                var cells = row.Elements<A.TableCell>()
                    .Select(c => Normalize(string.Concat(c.Descendants<A.Text>().Select(t => t.Text))))
                    .Where(c => c.Length > 0)
                    .ToList();
                if (cells.Count > 0) tableRows.Add(string.Join(", ", cells));
            }
        }

        var images = slide.Descendants<P.Picture>()
            .Select(p => p.NonVisualPictureProperties?.NonVisualDrawingProperties?.Description?.Value)
            .Select(d => Normalize(d ?? ""))
            .Where(d => d.Length > 0)
            .ToList();

        var notes = "";
        if (part.NotesSlidePart?.NotesSlide is { } notesSlide)
        {
            var bodyShapes = notesSlide.Descendants<P.Shape>().Where(s =>
                s.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?
                    .PlaceholderShape?.Type?.Value == P.PlaceholderValues.Body);
            notes = string.Join(" ", bodyShapes.SelectMany(s => ParagraphsOf(s.TextBody)));
        }

        return new SlideContent(number, title, paragraphs, tableRows, images, notes, isHidden);
    }

    private static bool IsTitle(P.Shape shape)
    {
        var type = shape.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?
            .PlaceholderShape?.Type?.Value;
        return type is P.PlaceholderValues.Title or P.PlaceholderValues.CenteredTitle;
    }

    private static IEnumerable<string> ParagraphsOf(P.TextBody? body)
    {
        if (body is null) yield break;
        foreach (var paragraph in body.Elements<A.Paragraph>())
        {
            var text = Normalize(string.Concat(paragraph.Descendants<A.Text>().Select(t => t.Text)));
            if (text.Length > 0) yield return text;
        }
    }

    private static string Normalize(string text) =>
        string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
