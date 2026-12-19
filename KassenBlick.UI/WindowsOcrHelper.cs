using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace KassenBlick.UI;

public static class WindowsOcrHelper
{
    /// <summary>Führt auf gescannten PDF-Seiten oder Bilddateien (JPG/PNG/BMP) Windows-OCR aus.</summary>
    public static async Task<string> RecognizeTextAsync(string filePath)
    {
        try
        {
            var ocrEngine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("de-DE"))
                            ?? OcrEngine.TryCreateFromUserProfileLanguages();
            if (ocrEngine == null) return "";

            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            var storageFile = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(filePath));

            if (ext == ".pdf")
            {
                var pdfDoc = await PdfDocument.LoadFromFileAsync(storageFile);
                var sb = new StringBuilder();
                uint maxPages = Math.Min(pdfDoc.PageCount, 5u); // Erste 5 Seiten per OCR lesen
                for (uint i = 0; i < maxPages; i++)
                {
                    using var page = pdfDoc.GetPage(i);
                    using var stream = new InMemoryRandomAccessStream();
                    // Hohe Auflösung (2x) für deutlich bessere OCR-Genauigkeit bei kleinen Zahlen
                    var renderOpts = new PdfPageRenderOptions
                    {
                        DestinationWidth = (uint)(page.Size.Width * 2.0),
                        DestinationHeight = (uint)(page.Size.Height * 2.0)
                    };
                    await page.RenderToStreamAsync(stream, renderOpts);
                    stream.Seek(0);

                    var decoder = await BitmapDecoder.CreateAsync(stream);
                    using var softBmp = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
                    var result = await ocrEngine.RecognizeAsync(softBmp);
                    if (!string.IsNullOrWhiteSpace(result?.Text))
                        sb.AppendLine(result.Text);
                }
                return sb.ToString();
            }

            if (ext is ".jpg" or ".jpeg" or ".png" or ".bmp")
            {
                using var stream = await storageFile.OpenAsync(FileAccessMode.Read);
                var decoder = await BitmapDecoder.CreateAsync(stream);
                // Kleine Screenshots/Scans auf 2x hochskalieren für maximale OCR-Trefferquote
                uint scale = (decoder.PixelWidth < 1400) ? 2u : 1u;
                var transform = new BitmapTransform
                {
                    ScaledWidth = decoder.PixelWidth * scale,
                    ScaledHeight = decoder.PixelHeight * scale,
                    InterpolationMode = BitmapInterpolationMode.Cubic
                };
                using var softBmp = await decoder.GetSoftwareBitmapAsync(
                    BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                    ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);

                var result = await ocrEngine.RecognizeAsync(softBmp);
                return result?.Text ?? "";
            }

        }
        catch
        {
            // Falls Windows-Sprachpaket fehlt oder Datei gesperrt ist, still zurückfallen
        }
        return "";
    }
    /// <summary>Beschreibt ein per Windows-OCR erkanntes Wort samt exakter Position auf der Seite.</summary>
    public record OcrWordBox(string Text, double X, double Y, double Width, double Height, double PageWidth, double PageHeight);

    /// <summary>Liefert für Bilddateien oder die 1. PDF-Seite alle erkannten Wörter inkl. Pixel-Koordinaten für das Overlay.</summary>
    /// <summary>Beschreibt eine per Windows-OCR erkannte Textzeile samt Position auf der Seite.</summary>
    public record OcrLineBox(string Text, double X, double Y, double Width, double Height, double PageWidth, double PageHeight);

    /// <summary>Liefert für Bilddateien oder die 1. PDF-Seite alle erkannten Zeilen inkl. Koordinaten und gerendertem Vorschaubild.</summary>
    public static async Task<(System.Windows.Media.Imaging.BitmapSource? PreviewImage, System.Collections.Generic.List<OcrLineBox> Lines)> RecognizeLinesWithBoundsAsync(string filePath)
    {
        var list = new System.Collections.Generic.List<OcrLineBox>();
        System.Windows.Media.Imaging.BitmapSource? previewBmp = null;

        try
        {
            var ocrEngine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("de-DE"))
                            ?? OcrEngine.TryCreateFromUserProfileLanguages();

            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            var storageFile = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(filePath));
            SoftwareBitmap? softBmp = null;

            if (ext == ".pdf")
            {
                var pdfDoc = await PdfDocument.LoadFromFileAsync(storageFile);
                if (pdfDoc.PageCount == 0) return (null, list);

                using var page = pdfDoc.GetPage(0);
                using var stream = new InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(stream, new PdfPageRenderOptions
                {
                    DestinationWidth = (uint)(page.Size.Width * 2.0),
                    DestinationHeight = (uint)(page.Size.Height * 2.0)
                });
                stream.Seek(0);

                // Vorschaubild für WPF-Image erzeugen
                var bmpImg = new System.Windows.Media.Imaging.BitmapImage();
                bmpImg.BeginInit();
                bmpImg.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmpImg.StreamSource = stream.AsStreamForRead();
                bmpImg.EndInit();
                bmpImg.Freeze();
                previewBmp = bmpImg;

                stream.Seek(0);
                var decoder = await BitmapDecoder.CreateAsync(stream);
                softBmp = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            }
            else if (ext is ".jpg" or ".jpeg" or ".png" or ".bmp")
            {
                using var stream = await storageFile.OpenAsync(FileAccessMode.Read);
                var decoder = await BitmapDecoder.CreateAsync(stream);
                uint scale = (decoder.PixelWidth < 1400) ? 2u : 1u;
                var transform = new BitmapTransform { ScaledWidth = decoder.PixelWidth * scale, ScaledHeight = decoder.PixelHeight * scale };
                softBmp = await decoder.GetSoftwareBitmapAsync(
                    BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                    ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
            }

            if (softBmp != null && ocrEngine != null)
            {
                using (softBmp)
                {
                    var result = await ocrEngine.RecognizeAsync(softBmp);
                    if (result != null)
                    {
                        foreach (var line in result.Lines)
                        {
                            if (line.Words.Count == 0) continue;
                            // Gesamtes Begrenzungsrechteck über alle Wörter der Zeile berechnen
                            double minX = double.MaxValue, minY = double.MaxValue, maxX = 0, maxY = 0;
                            foreach (var w in line.Words)
                            {
                                minX = Math.Min(minX, w.BoundingRect.X);
                                minY = Math.Min(minY, w.BoundingRect.Y);
                                maxX = Math.Max(maxX, w.BoundingRect.X + w.BoundingRect.Width);
                                maxY = Math.Max(maxY, w.BoundingRect.Y + w.BoundingRect.Height);
                            }
                            list.Add(new OcrLineBox(line.Text, minX, minY, maxX - minX, maxY - minY, softBmp.PixelWidth, softBmp.PixelHeight));
                        }
                    }
                }
            }
        }
        catch { }

        return (previewBmp, list);
    }
}
