using System.IO;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using SlideVoice.Models;
using A = DocumentFormat.OpenXml.Drawing;
using C = DocumentFormat.OpenXml.Drawing.Charts;
using Dgm = DocumentFormat.OpenXml.Drawing.Diagrams;
using P = DocumentFormat.OpenXml.Presentation;

namespace SlideVoice.Services;

/// <summary>
/// Открывает презентации любых распространённых форматов:
/// PowerPoint (.pptx, .pptm, .ppsx, .ppsm, .potx, .potm) — напрямую через Open XML SDK;
/// OpenDocument (.odp, .otp) и PDF — своими средствами;
/// старые .ppt/.pps/.pot и Keynote (.key) — через установленный PowerPoint или LibreOffice.
/// </summary>
public static class PresentationReader
{
    public const string FileFilter =
        "Все презентации|*.pptx;*.pptm;*.ppsx;*.ppsm;*.potx;*.potm;*.ppt;*.pps;*.pot;*.odp;*.otp;*.pdf;*.key" +
        "|PowerPoint (*.pptx, *.ppt, *.ppsx…)|*.pptx;*.pptm;*.ppsx;*.ppsm;*.potx;*.potm;*.ppt;*.pps;*.pot" +
        "|OpenDocument (*.odp)|*.odp;*.otp|PDF (*.pdf)|*.pdf|Keynote (*.key)|*.key";

    public static IReadOnlyList<SlideContent> Read(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        switch (extension)
        {
            case ".pptx" or ".pptm" or ".ppsx" or ".ppsm" or ".potx" or ".potm":
                return ReadOpenXml(path);
            case ".odp" or ".otp":
                return OpenDocumentReader.Read(path);
            case ".pdf":
                return PdfReader.Read(path);
            case ".ppt" or ".pps" or ".pot" or ".key":
                var converted = LegacyConverter.ToPptx(path);
                try { return ReadOpenXml(converted); }
                finally { TryDelete(converted); }
            default:
                throw new NotSupportedException($"Формат «{extension}» не поддерживается.");
        }
    }

    // ----- PowerPoint (Open XML) -------------------------------------------

    private static IReadOnlyList<SlideContent> ReadOpenXml(string path)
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
                    .Select(c => TextOf(c))
                    .Where(c => c.Length > 0)
                    .ToList();
                if (cells.Count > 0) tableRows.Add(string.Join(", ", cells));
            }
        }

        var visuals = new List<SlideVisual>();
        foreach (var picture in slide.Descendants<P.Picture>())
            visuals.Add(ReadPicture(part, picture));

        foreach (var frame in slide.Descendants<P.GraphicFrame>())
        {
            if (frame.Descendants<C.ChartReference>().FirstOrDefault()?.Id?.Value is { } chartId
                && part.GetPartById(chartId) is ChartPart chartPart)
            {
                visuals.Add(new SlideVisual(VisualKind.Chart, DescribeChart(chartPart)));
            }
            else if (frame.Descendants<Dgm.RelationshipIds>().FirstOrDefault()?.DataPart?.Value is { } dataId
                     && part.GetPartById(dataId) is DiagramDataPart diagramPart)
            {
                var items = diagramPart.DataModelRoot?.Descendants<A.Text>()
                    .Select(t => Normalize(t.Text)).Where(t => t.Length > 0).ToList() ?? new List<string>();
                if (items.Count > 0)
                    visuals.Add(new SlideVisual(VisualKind.Diagram, "Схема: " + string.Join(", ", items) + "."));
            }
        }

        var notes = "";
        if (part.NotesSlidePart?.NotesSlide is { } notesSlide)
        {
            var bodyShapes = notesSlide.Descendants<P.Shape>().Where(s =>
                s.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?
                    .PlaceholderShape?.Type?.Value == P.PlaceholderValues.Body);
            notes = string.Join(" ", bodyShapes.SelectMany(s => ParagraphsOf(s.TextBody)));
        }

        return new SlideContent(number, title, paragraphs, tableRows, visuals, notes, isHidden);
    }

    private static SlideVisual ReadPicture(SlidePart part, P.Picture picture)
    {
        var properties = picture.NonVisualPictureProperties?.NonVisualDrawingProperties;
        var alt = Normalize(properties?.Description?.Value ?? "");
        if (alt.Length == 0) alt = Normalize(properties?.Title?.Value ?? "");

        byte[]? data = null;
        string? type = null;
        try
        {
            if (picture.BlipFill?.Blip?.Embed?.Value is { } imageId && part.GetPartById(imageId) is ImagePart image)
            {
                using var stream = image.GetStream();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                data = buffer.ToArray();
                type = image.ContentType;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Чтение картинки", ex);   // повреждённая картинка не мешает читать слайд
        }
        return new SlideVisual(VisualKind.Image, alt, data, type);
    }

    /// <summary>«Столбчатая диаграмма «Продажи». Выручка: январь — 10, февраль — 12…»</summary>
    private static string DescribeChart(ChartPart chartPart)
    {
        var space = chartPart.ChartSpace;
        if (space is null) return "Диаграмма.";

        var title = string.Join(" ", space.Descendants<C.Title>().FirstOrDefault()?
            .Descendants<A.Text>().Select(t => t.Text) ?? Enumerable.Empty<string>()).Trim();
        var plot = space.Descendants<C.PlotArea>().FirstOrDefault();
        var kind = plot?.ChildElements.FirstOrDefault(e => e.LocalName.EndsWith("Chart", StringComparison.Ordinal))?.LocalName;
        var kindName = kind switch
        {
            "barChart" or "bar3DChart" => "Столбчатая диаграмма",
            "lineChart" or "line3DChart" => "Линейная диаграмма",
            "pieChart" or "pie3DChart" or "ofPieChart" => "Круговая диаграмма",
            "doughnutChart" => "Кольцевая диаграмма",
            "areaChart" or "area3DChart" => "Диаграмма с областями",
            "scatterChart" or "bubbleChart" => "Точечная диаграмма",
            "radarChart" => "Лепестковая диаграмма",
            _ => "Диаграмма",
        };

        var parts = new List<string> { title.Length > 0 ? $"{kindName} «{title}»." : $"{kindName}." };
        var series = plot?.Descendants().Where(e => e.LocalName == "ser").Take(4) ?? Enumerable.Empty<OpenXmlElement>();
        foreach (var ser in series)
        {
            var name = string.Join(" ", ser.Elements<C.SeriesText>().SelectMany(Values));
            var categories = ser.Elements<C.CategoryAxisData>().SelectMany(Values).ToList();
            var values = ser.Elements<C.Values>().SelectMany(Values).ToList();
            var points = values.Select((v, i) => i < categories.Count ? $"{categories[i]} — {v}" : v).Take(8).ToList();
            if (points.Count == 0) continue;
            var more = values.Count > 8 ? " и другие" : "";
            parts.Add((name.Length > 0 ? $"{name}: " : "") + string.Join(", ", points) + more + ".");
        }
        return string.Join(" ", parts);

        static IEnumerable<string> Values(OpenXmlElement element) =>
            element.Descendants<C.NumericValue>().Select(v => Normalize(v.Text)).Where(v => v.Length > 0);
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

    private static string TextOf(OpenXmlElement element) =>
        Normalize(string.Concat(element.Descendants<A.Text>().Select(t => t.Text)));

    internal static string Normalize(string text) =>
        string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
