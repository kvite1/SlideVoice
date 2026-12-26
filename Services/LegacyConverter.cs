using System.Diagnostics;
using System.IO;

namespace SlideVoice.Services;

/// <summary>
/// Старые презентации (.ppt, .pps, .pot) и Keynote (.key) переводятся в .pptx
/// установленным PowerPoint или бесплатным LibreOffice, затем читаются как обычно.
/// </summary>
public static class LegacyConverter
{
    private const int PowerPointSaveAsPptx = 24;   // ppSaveAsOpenXMLPresentation
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    public static string ToPptx(string source)
    {
        var folder = Path.Combine(Path.GetTempPath(), "SlideVoice");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".pptx");

        var isKeynote = Path.GetExtension(source).Equals(".key", StringComparison.OrdinalIgnoreCase);
        if ((!isKeynote && TryPowerPoint(source, target)) || TryLibreOffice(source, folder, target))
            return target;

        throw new NotSupportedException(isKeynote
            ? "Чтобы открыть презентацию Keynote, установите бесплатный LibreOffice или сохраните файл в Keynote в формате PowerPoint (.pptx)."
            : "Чтобы открыть старый формат .ppt, нужен установленный PowerPoint или бесплатный LibreOffice. " +
              "Можно также пересохранить файл в формате .pptx.");
    }

    private static bool TryPowerPoint(string source, string target)
    {
        var type = Type.GetTypeFromProgID("PowerPoint.Application");
        if (type is null) return false;

        var ok = false;
        // Автоматизация Office работает в однопоточном COM-апартаменте
        var thread = new Thread(() =>
        {
            dynamic? app = null;
            dynamic? presentation = null;
            try
            {
                app = Activator.CreateInstance(type);
                // Open(FileName, ReadOnly = msoTrue, Untitled = msoFalse, WithWindow = msoFalse)
                presentation = app!.Presentations.Open(source, -1, 0, 0);
                presentation!.SaveAs(target, PowerPointSaveAsPptx);
                ok = File.Exists(target);
            }
            catch (Exception ex)
            {
                Log.Error("Конвертация через PowerPoint", ex);
            }
            finally
            {
                try { presentation?.Close(); } catch (Exception) { }
                try { app?.Quit(); } catch (Exception) { }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join(Timeout);
        return ok;
    }

    private static bool TryLibreOffice(string source, string folder, string target)
    {
        var soffice = FindLibreOffice();
        if (soffice is null) return false;
        try
        {
            var info = new ProcessStartInfo(soffice)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            };
            foreach (var arg in new[] { "--headless", "--convert-to", "pptx", "--outdir", folder, source })
                info.ArgumentList.Add(arg);

            using var process = Process.Start(info);
            if (process is null || !process.WaitForExit((int)Timeout.TotalMilliseconds)) return false;

            var produced = Path.Combine(folder, Path.GetFileNameWithoutExtension(source) + ".pptx");
            if (!File.Exists(produced)) return false;
            File.Move(produced, target, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Конвертация через LibreOffice", ex);
            return false;
        }
    }

    private static string? FindLibreOffice()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        };
        return roots.Where(r => r.Length > 0)
            .Select(r => Path.Combine(r, "LibreOffice", "program", "soffice.exe"))
            .FirstOrDefault(File.Exists);
    }
}
