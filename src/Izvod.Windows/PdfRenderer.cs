using System.Drawing;
using System.Drawing.Imaging;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Izvod.Windows;

/// <summary>
/// Локални приказ PDF-а помоћу Windows-овог уграђеног PDF механизма (Windows.Data.Pdf).
/// Ништа се не шаље ван рачунара и не отвара се ниједан прозор.
/// </summary>
public sealed class LoadedPdf : IDisposable
{
    private readonly InMemoryRandomAccessStream _stream;
    public PdfDocument Document { get; }
    public int PageCount => (int)Document.PageCount;

    private LoadedPdf(InMemoryRandomAccessStream s, PdfDocument d)
    {
        _stream = s;
        Document = d;
    }

    public static LoadedPdf Load(byte[] data)
    {
        var ras = new InMemoryRandomAccessStream();
        using (var w = new DataWriter(ras))
        {
            w.WriteBytes(data);
            w.StoreAsync().AsTask().GetAwaiter().GetResult();
            w.FlushAsync().AsTask().GetAwaiter().GetResult();
            w.DetachStream();
        }
        ras.Seek(0);
        var doc = PdfDocument.LoadFromStreamAsync(ras).AsTask().GetAwaiter().GetResult();
        return new LoadedPdf(ras, doc);
    }

    /// <summary>Величина стране у инчима.</summary>
    public SizeF PageSizeInches(int index)
    {
        using var page = Document.GetPage((uint)index);
        return new SizeF((float)(page.Size.Width / 96.0), (float)(page.Size.Height / 96.0));
    }

    /// <summary>
    /// Приказује хоризонталну траку стране (редови пиксела rowStart..rowEnd од укупно totalH)
    /// при укупној ширини totalW пиксела. Траке штеде меморију при 600 dpi.
    /// </summary>
    public Bitmap RenderBand(int index, int totalW, int totalH, int rowStart, int rowEnd)
    {
        using var page = Document.GetPage((uint)index);
        var pw = page.Size.Width;
        var ph = page.Size.Height;
        var opts = new PdfPageRenderOptions
        {
            SourceRect = new global::Windows.Foundation.Rect(0, ph * rowStart / totalH, pw, ph * (rowEnd - rowStart) / totalH),
            DestinationWidth = (uint)totalW,
            DestinationHeight = (uint)(rowEnd - rowStart),
            BackgroundColor = new global::Windows.UI.Color { A = 255, R = 255, G = 255, B = 255 },
            BitmapEncoderId = BitmapEncoder.BmpEncoderId,
        };
        using var outStream = new InMemoryRandomAccessStream();
        page.RenderToStreamAsync(outStream, opts).AsTask().GetAwaiter().GetResult();
        outStream.Seek(0);
        using var net = outStream.AsStreamForRead();
        using var ms = new MemoryStream();
        net.CopyTo(ms);
        ms.Position = 0;
        using var tmp = new Bitmap(ms);
        // копија независна од тока
        var bmp = new Bitmap(tmp.Width, tmp.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp)) g.DrawImage(tmp, new Rectangle(0, 0, tmp.Width, tmp.Height));
        return bmp;
    }

    /// <summary>Цела страна као слика (за преглед/тест), ширине widthPx.</summary>
    public Bitmap RenderPage(int index, int widthPx)
    {
        var s = PageSizeInches(index);
        var h = (int)Math.Round(widthPx * s.Height / s.Width);
        return RenderBand(index, widthPx, h, 0, h);
    }

    public void Dispose()
    {
        _stream.Dispose();
    }
}
