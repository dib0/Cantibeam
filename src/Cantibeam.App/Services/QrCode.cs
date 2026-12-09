using Avalonia.Media.Imaging;
using QRCoder;

namespace Cantibeam.App.Services;

/// <summary>QR codes for addresses a phone can scan, such as the lyrics page and the remote control.</summary>
public static class QrCode
{
    /// <summary>A black-on-white PNG of <paramref name="text"/>, <paramref name="pixelsPerModule"/> pixels per square, with a quiet zone.</summary>
    public static byte[] Png(string text, int pixelsPerModule = 8)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(pixelsPerModule);
    }

    public static Bitmap Bitmap(string text)
    {
        using var stream = new MemoryStream(Png(text));
        return new Bitmap(stream);
    }
}
