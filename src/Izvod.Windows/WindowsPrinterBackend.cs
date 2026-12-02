using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using System.Drawing.Text;
using System.Management;
using Izvod.Core;

namespace Izvod.Windows;

/// <summary>Извор страна које се штампају као слика (PDF извод или пробна страна).</summary>
public interface IRasterSource : IDisposable
{
    int PageCount { get; }
    SizeF PageSizeInches(int index);
    Bitmap RenderBand(int index, int totalW, int totalH, int rowStart, int rowEnd);
}

internal sealed class PdfRasterSource : IRasterSource
{
    private readonly LoadedPdf _pdf;
    public PdfRasterSource(LoadedPdf pdf) => _pdf = pdf;
    public int PageCount => _pdf.PageCount;
    public SizeF PageSizeInches(int index) => _pdf.PageSizeInches(index);
    public Bitmap RenderBand(int index, int totalW, int totalH, int rowStart, int rowEnd) => _pdf.RenderBand(index, totalW, totalH, rowStart, rowEnd);
    public void Dispose() => _pdf.Dispose();
}

/// <summary>
/// Штампа на Windows-у. Документ се локално претвара у слику (600 dpi) и шаље ИСКЉУЧИВО на штампач са
/// тачно задатим називом. Драјвер штампача не добија фонтове, па не може ни да их погрешно замени.
/// </summary>
public sealed class WindowsPrinterBackend : IPrinterBackend
{
    private readonly Func<int> _maxDpi;
    private const int BandRows = 1024;

    public WindowsPrinterBackend(Func<int>? maxDpi = null) => _maxDpi = maxDpi ?? (() => 600);

    public IReadOnlyList<string> InstalledPrinters() =>
        PrinterSettings.InstalledPrinters.Cast<string>().ToList();

    public PrinterState GetState(string printerName)
    {
        var st = new PrinterState();
        using var s = new ManagementObjectSearcher(
            "SELECT Name, DriverName, PortName, WorkOffline, PrinterStatus, DetectedErrorState, ExtendedPrinterStatus, Default " +
            $"FROM Win32_Printer WHERE Name = '{Wql(printerName)}'");
        foreach (ManagementObject o in s.Get())
        {
            using (o)
            {
                if (!string.Equals(o["Name"] as string, printerName, StringComparison.Ordinal)) continue;
                st.Exists = true;
                st.DriverName = o["DriverName"] as string;
                st.PortName = o["PortName"] as string;
                st.IsDefault = o["Default"] is true;
                var offline = o["WorkOffline"] is true;
                var status = Convert.ToInt32(o["PrinterStatus"] ?? 0);
                var detected = Convert.ToInt32(o["DetectedErrorState"] ?? 0);
                var ext = Convert.ToInt32(o["ExtendedPrinterStatus"] ?? 0);
                st.Problem = offline ? "Штампач је у Windows-у постављен на „рад ван мреже“ или није повезан."
                    : status == 7 || ext == 7 || detected == 9 ? "Штампач је искључен или није повезан."
                    : ext == 8 ? "Штампач је паузиран у Windows-у."
                    : detected == 4 ? "Штампач нема папира."
                    : detected == 6 ? "Штампач нема тонера."
                    : detected == 7 ? "Отворен је поклопац штампача."
                    : detected == 8 ? "Папир се заглавио у штампачу."
                    : ext == 9 ? "Штампач пријављује грешку."
                    : ext == 11 ? "Штампач није доступан."
                    : null;
                st.Ready = st.Problem is null;
            }
        }
        return st;
    }

    public IReadOnlyList<SpoolJob> FindJobs(string printerName, string documentName)
    {
        var list = new List<SpoolJob>();
        if (string.IsNullOrEmpty(printerName) || string.IsNullOrEmpty(documentName)) return list;
        using var s = new ManagementObjectSearcher(
            $"SELECT Name, JobId, Document, JobStatus, StatusMask FROM Win32_PrintJob WHERE Document = '{Wql(documentName)}'");
        foreach (ManagementObject o in s.Get())
        {
            using (o)
            {
                var name = o["Name"] as string ?? "";
                // Name = "<штампач>, <JobId>"
                var comma = name.LastIndexOf(',');
                var pn = comma > 0 ? name[..comma] : name;
                if (!string.Equals(pn, printerName, StringComparison.Ordinal)) continue;
                var mask = Convert.ToInt64(o["StatusMask"] ?? 0L);
                list.Add(new SpoolJob
                {
                    JobId = Convert.ToInt32(o["JobId"] ?? 0),
                    Document = o["Document"] as string ?? "",
                    StatusText = o["JobStatus"] as string ?? "",
                    Paused = (mask & 0x1) != 0,
                    Error = (mask & 0x2) != 0 || (mask & 0x400) != 0,
                    Deleting = (mask & 0x4) != 0 || (mask & 0x100) != 0,
                    Printing = (mask & 0x10) != 0,
                    Offline = (mask & 0x20) != 0,
                    PaperOut = (mask & 0x40) != 0,
                    Printed = (mask & 0x80) != 0,
                    Blocked = (mask & 0x200) != 0,
                });
            }
        }
        return list;
    }

    public int ValidatePdf(byte[] pdf)
    {
        using var doc = LoadedPdf.Load(pdf);
        if (doc.PageCount <= 0) throw new InvalidOperationException("PDF нема страна.");
        using var probe = doc.RenderPage(0, 200); // проба приказа прве стране
        return doc.PageCount;
    }

    public int Submit(string printerName, string documentName, byte[] pdf, CancellationToken ct)
    {
        IRasterSource src;
        try { src = new PdfRasterSource(LoadedPdf.Load(pdf)); }
        catch (Exception ex) { throw new PrintSubmitException("PDF не може да се отвори: " + ex.Message, notSubmitted: true, ex); }
        using (src) return PrintRaster(printerName, documentName, src, ct);
    }

    public int PrintTestPage(string printerName, string documentName)
    {
        using var src = new TestPageSource(printerName);
        return PrintRaster(printerName, documentName, src, CancellationToken.None);
    }

    /// <summary>Заједнички пут штампе. Једино место у апликацији које шаље посао у Windows ред.</summary>
    public int PrintRaster(string printerName, string documentName, IRasterSource src, CancellationToken ct)
    {
        // 1) Апсолутна забрана подразумеваног/другог штампача.
        if (string.IsNullOrWhiteSpace(printerName))
            throw new PrintSubmitException("Назив штампача није подешен.", notSubmitted: true);
        if (!InstalledPrinters().Contains(printerName, StringComparer.Ordinal))
            throw new PrintSubmitException($"Штампач „{printerName}“ не постоји.", notSubmitted: true);
        if (src.PageCount <= 0)
            throw new PrintSubmitException("Документ нема страна.", notSubmitted: true);

        using var pd = new PrintDocument();
        pd.PrinterSettings.PrinterName = printerName;
        if (!pd.PrinterSettings.IsValid || !string.Equals(pd.PrinterSettings.PrinterName, printerName, StringComparison.Ordinal))
            throw new PrintSubmitException($"Штампач „{printerName}“ није исправан.", notSubmitted: true);

        pd.PrintController = new StandardPrintController(); // без прозора/дијалога
        pd.DocumentName = documentName;
        pd.PrinterSettings.Copies = 1;
        pd.PrinterSettings.Collate = false;
        pd.OriginAtMargins = false;

        var pageIndex = 0;
        var started = false;
        Exception? pageError = null;

        pd.BeginPrint += (_, _) => started = true;
        pd.QueryPageSettings += (_, e) =>
        {
            var size = src.PageSizeInches(pageIndex);
            e.PageSettings.Landscape = size.Width > size.Height * 1.05f;
            e.PageSettings.Color = false;
        };
        pd.PrintPage += (_, e) =>
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                DrawPage(e.Graphics!, src, pageIndex);
                pageIndex++;
                e.HasMorePages = pageIndex < src.PageCount;
            }
            catch (Exception ex)
            {
                pageError = ex;
                e.Cancel = true;
                e.HasMorePages = false;
            }
        };

        try
        {
            pd.Print();
        }
        catch (Exception ex)
        {
            throw new PrintSubmitException("Грешка при слању на штампу: " + ex.Message, notSubmitted: !started, ex);
        }
        if (pageError is not null)
            throw new PrintSubmitException("Грешка при припреми стране " + (pageIndex + 1) + ": " + pageError.Message, notSubmitted: false, pageError);
        return pageIndex;
    }

    private void DrawPage(Graphics g, IRasterSource src, int index)
    {
        g.PageUnit = GraphicsUnit.Pixel;
        var dpiX = g.DpiX;
        var dpiY = g.DpiY;
        var renderDpi = (int)Math.Min(_maxDpi(), Math.Min(dpiX, dpiY));
        if (renderDpi < 150) renderDpi = 150;

        // Штампљива површина у пикселима уређаја (узима у обзир оријентацију).
        var clip = g.VisibleClipBounds;
        var paWIn = clip.Width / dpiX;
        var paHIn = clip.Height / dpiY;

        var size = src.PageSizeInches(index);
        var scale = Math.Min(1f, Math.Min(paWIn / size.Width, paHIn / size.Height));
        var outWIn = size.Width * scale;
        var outHIn = size.Height * scale;
        var offX = clip.X + (paWIn - outWIn) / 2f * dpiX;
        var offY = clip.Y + (paHIn - outHIn) / 2f * dpiY;

        var totalW = Math.Max(1, (int)Math.Round(outWIn * renderDpi));
        var totalH = Math.Max(1, (int)Math.Round(outHIn * renderDpi));
        var sx = dpiX / renderDpi;
        var sy = dpiY / renderDpi;

        var same = Math.Abs(sx - 1f) < 0.001f && Math.Abs(sy - 1f) < 0.001f;
        g.InterpolationMode = same ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.CompositingQuality = CompositingQuality.HighQuality;

        for (var row = 0; row < totalH; row += BandRows)
        {
            var end = Math.Min(totalH, row + BandRows);
            using var band = src.RenderBand(index, totalW, totalH, row, end);
            var dest = new RectangleF(offX, offY + row * sy, totalW * sx, (end - row) * sy);
            g.DrawImage(band, dest, new RectangleF(0, 0, band.Width, band.Height), GraphicsUnit.Pixel);
        }
    }

    private static string Wql(string s) => s.Replace("\\", "\\\\").Replace("'", "\\'");
}

/// <summary>Пробна страна са свим словима српске ћирилице и латинице.</summary>
internal sealed class TestPageSource : IRasterSource
{
    private readonly string _printer;
    private readonly DateTime _time = DateTime.Now;
    public TestPageSource(string printer) => _printer = printer;
    public int PageCount => 1;
    public SizeF PageSizeInches(int index) => new(8.27f, 11.69f); // A4

    public Bitmap RenderBand(int index, int totalW, int totalH, int rowStart, int rowEnd)
    {
        var bmp = new Bitmap(totalW, rowEnd - rowStart);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.White);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.TranslateTransform(0, -rowStart);
        var dpi = totalW / 8.27f;
        float y = 0.8f * dpi;
        void Line(string text, float pt, FontStyle style = FontStyle.Regular, string family = "Arial")
        {
            using var f = new Font(family, pt * dpi / 72f, style, GraphicsUnit.Pixel);
            g.DrawString(text, f, Brushes.Black, 0.8f * dpi, y);
            y += f.GetHeight() * 1.25f;
        }
        Line("ИЗВОД – пробна страна", 20, FontStyle.Bold);
        Line($"Штампач: {_printer}", 11);
        Line($"Време: {_time:dd.MM.yyyy. HH:mm:ss}", 11);
        y += 0.2f * dpi;
        Line("Ћирилица:", 12, FontStyle.Bold);
        Line("А Б В Г Д Ђ Е Ж З И Ј К Л Љ М Н Њ О П Р С Т Ћ У Ф Х Ц Ч Џ Ш", 13);
        Line("а б в г д ђ е ж з и ј к л љ м н њ о п р с т ћ у ф х ц ч џ ш", 13);
        Line("Латиница:", 12, FontStyle.Bold);
        Line("A B C Č Ć D Dž Đ E F G H I J K L Lj M N Nj O P R S Š T U V Z Ž", 13);
        Line("a b c č ć d dž đ e f g h i j k l lj m n nj o p r s š t u v z ž", 13);
        Line("Бројеви и знаци: 0 1 2 3 4 5 6 7 8 9  ,  .  -  /  %  RSD 1.234.567,89", 13);
        Line("Courier New: Račun 265-0000000987654-32  Ђорђе Шћепановић", 12, FontStyle.Regular, "Courier New");
        Line("Times New Roman: Uplata – Žiro račun – Ђурђевдан", 12, FontStyle.Regular, "Times New Roman");
        y += 0.3f * dpi;
        Line("Ако су сва слова изнад исправно одштампана, штампа извода ће бити исправна.", 11, FontStyle.Italic);
        Line("© Slavia Brothers, Geneva", 9);
        using var pen = new Pen(Color.Black, Math.Max(1, dpi / 100f));
        g.DrawRectangle(pen, 0.5f * dpi, 0.5f * dpi, 7.27f * dpi, 10.69f * dpi);
        return bmp;
    }

    public void Dispose() { }
}
