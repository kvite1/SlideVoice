using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace SlideVoice.Services;

/// <summary>
/// Распознаёт текст на картинках встроенным в Windows 10/11 распознавателем (OCR):
/// работает без интернета. Русский язык используется, если он установлен в системе.
/// </summary>
public static class ImageTextRecognizer
{
    private const int MaxLength = 400;
    private static readonly string[] Supported = { "image/png", "image/jpeg", "image/jpg", "image/gif", "image/bmp", "image/tiff" };
    private static OcrEngine? _engine;
    private static bool _engineChecked;

    public static bool CanRecognize(string? contentType) =>
        contentType is not null && Supported.Contains(contentType.ToLowerInvariant());

    /// <summary>Текст с картинки или пустая строка, если текста нет или распознать нельзя.</summary>
    public static async Task<string> RecognizeAsync(byte[] image)
    {
        var engine = Engine();
        if (engine is null) return "";

        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(image);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }
        stream.Seek(0);

        var decoder = await BitmapDecoder.CreateAsync(stream);
        var transform = new BitmapTransform();
        var max = OcrEngine.MaxImageDimension;
        if (decoder.PixelWidth > max || decoder.PixelHeight > max)
        {
            var k = Math.Min((double)max / decoder.PixelWidth, (double)max / decoder.PixelHeight);
            transform.ScaledWidth = (uint)(decoder.PixelWidth * k);
            transform.ScaledHeight = (uint)(decoder.PixelHeight * k);
        }

        using var bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        var result = await engine.RecognizeAsync(bitmap);

        var text = PresentationReader.Normalize(string.Join(" ", result.Lines.Select(l => l.Text)));
        if (text.Count(char.IsLetterOrDigit) < 3) return "";      // случайные символы — не текст
        return text.Length <= MaxLength ? text : text[..MaxLength] + "…";
    }

    private static OcrEngine? Engine()
    {
        if (_engineChecked) return _engine;
        _engineChecked = true;
        try
        {
            _engine = OcrEngine.TryCreateFromLanguage(new global::Windows.Globalization.Language("ru"))
                      ?? OcrEngine.TryCreateFromUserProfileLanguages();
            if (_engine is null) Log.Info("Распознавание текста недоступно: в Windows нет языковых пакетов OCR.");
        }
        catch (Exception ex)
        {
            Log.Error("Распознавание текста", ex);
        }
        return _engine;
    }
}
