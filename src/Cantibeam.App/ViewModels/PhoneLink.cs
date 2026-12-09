using Avalonia.Media.Imaging;
using Cantibeam.App.Services;

namespace Cantibeam.App.ViewModels;

/// <summary>An address a phone or tablet can open, such as the lyrics page, with a QR code to scan it.</summary>
public sealed class PhoneLink(string label, string address)
{
    private Bitmap? _qr;

    /// <summary>What it opens, such as "Lyrics:" or "Remote:".</summary>
    public string Label { get; } = label;

    public string Address { get; } = address;

    /// <summary>Made when first shown: most sessions never open the QR codes.</summary>
    public Bitmap Qr => _qr ??= QrCode.Bitmap(Address);
}
