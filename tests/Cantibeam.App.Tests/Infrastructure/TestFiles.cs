using System.Globalization;
using System.IO.Compression;
using System.Text;
using SkiaSharp;

namespace Cantibeam.App.Tests;

/// <summary>Writes small media, PDF, Bible and Word files for tests.</summary>
internal static class TestFiles
{
    public static string Png(string path, int width = 64, int height = 32, SKColor? color = null)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color ?? SKColors.CornflowerBlue);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    /// <summary>A JPEG with an EXIF orientation tag (1 upright, 6 turned right, and so on), as phones write them.</summary>
    public static string JpegWithOrientation(string path, int width, int height, ushort orientation, bool twoColours = false)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.OrangeRed);
        if (twoColours)
        {
            // Red left half, blue right half: shows where the picture's left side ends up.
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Red);
            canvas.DrawRect(width / 2, 0, width - width / 2, height, new SKPaint { Color = SKColors.Blue });
        }

        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        var jpeg = data.ToArray();

        // APP1 "Exif" segment: a little-endian TIFF header with one IFD entry, Orientation (0x0112), SHORT.
        var exif = new List<byte>();
        exif.AddRange("Exif\0\0"u8.ToArray());
        exif.AddRange([(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0]);
        exif.AddRange([1, 0]);
        exif.AddRange([0x12, 0x01, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0]);
        exif.AddRange([0, 0, 0, 0]);
        var length = exif.Count + 2;
        var output = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE1, (byte)(length >> 8), (byte)length };
        output.AddRange(exif);
        output.AddRange(jpeg.Skip(2));
        File.WriteAllBytes(path, [.. output]);
        return path;
    }

    /// <summary>A PDF with empty pages of the given sizes (points); none gives a PDF without pages.</summary>
    public static string Pdf(string path, params (int Width, int Height)[] pages) => WritePdf(path, pages, encrypted: false);

    /// <summary>A PDF that needs a password to open.</summary>
    public static string PasswordPdf(string path) => WritePdf(path, [(200, 100)], encrypted: true);

    private static string WritePdf(string path, (int Width, int Height)[] pages, bool encrypted)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{string.Join(' ', pages.Select((_, i) => $"{i + 3} 0 R"))}] /Count {pages.Length} >>",
        };
        objects.AddRange(pages.Select(p => $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {p.Width} {p.Height}] >>"));
        if (encrypted)
        {
            var hex = new string('A', 64);
            objects.Add($"<< /Filter /Standard /V 1 /R 2 /O <{hex}> /U <{hex}> /P -4 >>");
        }

        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(pdf.ToString()));
            pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xref = Encoding.ASCII.GetByteCount(pdf.ToString());
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            pdf.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        var encrypt = encrypted ? $" /Encrypt {objects.Count} 0 R /ID [<0123456789ABCDEF0123456789ABCDEF> <0123456789ABCDEF0123456789ABCDEF>]" : string.Empty;
        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R{encrypt} >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllText(path, pdf.ToString(), Encoding.ASCII);
        return path;
    }

    /// <summary>Half a second of silence as a WAV file.</summary>
    public static string Wav(string path)
    {
        const int rate = 8000;
        var samples = rate / 2;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("RIFF"u8);
        writer.Write(36 + samples * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples * 2);
        writer.Write(new byte[samples * 2]);
        return path;
    }

    /// <summary>A Zefania Bible with John 1 and John 3:16-18.</summary>
    public static string Bible(string path, string name = "Test Bible")
    {
        File.WriteAllText(path, $"""
            <?xml version="1.0" encoding="utf-8"?>
            <XMLBIBLE biblename="{name}">
              <BIBLEBOOK bnumber="43" bname="John" bsname="Jn">
                <CHAPTER cnumber="1"><VERS vnumber="1">In the beginning was the Word.</VERS></CHAPTER>
                <CHAPTER cnumber="2"><VERS vnumber="1">On the third day there was a wedding.</VERS></CHAPTER>
                <CHAPTER cnumber="3">
                  <VERS vnumber="16">For God so loved the world.</VERS>
                  <VERS vnumber="17">For God did not send his Son to condemn the world.</VERS>
                  <VERS vnumber="18">Whoever believes in him is not condemned.</VERS>
                </CHAPTER>
              </BIBLEBOOK>
            </XMLBIBLE>
            """);
        return path;
    }

    /// <summary>A Word document with one paragraph per line.</summary>
    public static string Docx(string path, params string[] paragraphs)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
        writer.Write("""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>""");
        foreach (var paragraph in paragraphs)
        {
            writer.Write($"<w:p><w:r><w:t>{System.Security.SecurityElement.Escape(paragraph)}</w:t></w:r></w:p>");
        }

        writer.Write("</w:body></w:document>");
        return path;
    }

    /// <summary>A Quelea schedule with one song and one announcement-like song.</summary>
    public static string QueleaSchedule(string path, bool withUnknownItem = false)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry("schedule.xml").Open(), Encoding.UTF8);
        writer.Write($"""
            <schedule>
              <song><title>Quelea Song</title><author>Me</author><sequence></sequence>
                <lyrics><section title="Verse 1"><lyrics>Line 1
            Line 2
            </lyrics></section></lyrics>
              </song>
              {(withUnknownItem ? "<timer>skipped</timer><fileimage>/missing/gone.png</fileimage>" : string.Empty)}
            </schedule>
            """);
        return path;
    }

    /// <summary>Silence as a wave file: 8 kHz, mono, 16 bits.</summary>
    public static string Wav(string path, TimeSpan length)
    {
        var size = (int)(length.TotalSeconds * 8000) * 2;
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + size);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(8000);
        writer.Write(16000);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(size);
        writer.Write(new byte[size]);
        return path;
    }
}
