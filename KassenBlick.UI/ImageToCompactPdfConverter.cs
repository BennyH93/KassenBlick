using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KassenBlick.UI;

public static class ImageToCompactPdfConverter
{
    private const int MaxEdgePx = 1600;
    private const int JpegQuality = 75;

    public static string ConvertImageToCompactPdf(string imagePath)
    {
        var src = new BitmapImage();
        src.BeginInit();
        src.CacheOption = BitmapCacheOption.OnLoad;
        src.UriSource = new Uri(Path.GetFullPath(imagePath));
        src.EndInit();
        src.Freeze();

        double scale = Math.Min(1.0, (double)MaxEdgePx / Math.Max(src.PixelWidth, src.PixelHeight));
        BitmapSource resized = scale < 1.0
            ? new TransformedBitmap(src, new ScaleTransform(scale, scale))
            : src;

        var encoder = new JpegBitmapEncoder { QualityLevel = JpegQuality };
        encoder.Frames.Add(BitmapFrame.Create(resized));
        using var jpgStream = new MemoryStream();
        encoder.Save(jpgStream);
        byte[] jpegBytes = jpgStream.ToArray();

        int pxW = resized.PixelWidth;
        int pxH = resized.PixelHeight;
        string ptW = (pxW * 72.0 / 150.0).ToString("0.##", CultureInfo.InvariantCulture);
        string ptH = (pxH * 72.0 / 150.0).ToString("0.##", CultureInfo.InvariantCulture);

        string outPdf = Path.Combine(
            Path.GetTempPath(),
            $"{Path.GetFileNameWithoutExtension(imagePath)}.pdf");

        WriteSingleImagePdf(outPdf, jpegBytes, pxW, pxH, ptW, ptH);
        return outPdf;
    }
    /// <summary>
    /// Wandelt Bilddateien (.jpg, .jpeg, .png, .bmp) in ein kompaktes PDF um und gibt den Zielpfad zurück.
    /// Alle anderen Formate (.pdf, .xml usw.) bleiben unverändert.
    /// </summary>
    public static (string PathToUse, string? TempPdfToDelete) PrepareForCapture(string filePath)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext is ".jpg" or ".jpeg" or ".png" or ".bmp")
        {
            string pdf = ConvertImageToCompactPdf(filePath);
            return (pdf, pdf);
        }

        return (filePath, null);
    }


    private static void WriteSingleImagePdf(string outPdf, byte[] jpeg, int pxW, int pxH, string ptW, string ptH)
    {
        var enc = Encoding.ASCII;
        var offsets = new List<long> { 0 };
        using var fs = new FileStream(outPdf, FileMode.Create, FileAccess.Write);

        void WriteAscii(string s) { var b = enc.GetBytes(s); fs.Write(b, 0, b.Length); }
        void BeginObj(int id) { offsets.Add(fs.Position); WriteAscii($"{id} 0 obj\n"); }

        WriteAscii("%PDF-1.4\n");
        BeginObj(1); WriteAscii("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        BeginObj(2); WriteAscii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        BeginObj(3); WriteAscii($"<< /Type /Page /Parent 2 0 R /Resources << /XObject << /Im0 4 0 R >> >> /MediaBox [0 0 {ptW} {ptH}] /Contents 5 0 R >>\nendobj\n");

        BeginObj(4);
        WriteAscii($"<< /Type /XObject /Subtype /Image /Width {pxW} /Height {pxH} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpeg.Length} >>\nstream\n");
        fs.Write(jpeg, 0, jpeg.Length);
        WriteAscii("\nendstream\nendobj\n");

        string content = $"q {ptW} 0 0 {ptH} 0 0 cm /Im0 Do Q\n";
        BeginObj(5);
        WriteAscii($"<< /Length {enc.GetByteCount(content)} >>\nstream\n{content}endstream\nendobj\n");

        long xrefPos = fs.Position;
        WriteAscii($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        for (int i = 1; i < offsets.Count; i++)
            WriteAscii($"{offsets[i]:D10} 00000 n \n");

        WriteAscii($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
    }
}
