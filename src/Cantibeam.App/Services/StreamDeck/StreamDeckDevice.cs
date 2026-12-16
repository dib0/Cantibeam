namespace Cantibeam.App.Services.StreamDeck;

/// <summary>A Stream Deck model Cantibeam can drive: its keys, how they are laid out, and the size of a key's picture.</summary>
public sealed record StreamDeckModel(string Name, int ProductId, int Keys, int Columns, int ImageSize)
{
    /// <summary>Elgato's USB vendor ID.</summary>
    public const int VendorId = 0x0FD9;

    /// <summary>
    /// The models with JPEG key pictures: Stream Deck (second version), MK.2 and XL. The first Stream Deck and the
    /// Mini take BMP pictures and are not supported.
    /// </summary>
    public static IReadOnlyList<StreamDeckModel> Supported { get; } =
    [
        new("Stream Deck", 0x006D, 15, 5, 72),
        new("Stream Deck MK.2", 0x0080, 15, 5, 72),
        new("Stream Deck MK.2", 0x00A5, 15, 5, 72),
        new("Stream Deck XL", 0x006C, 32, 8, 96),
        new("Stream Deck XL", 0x008F, 32, 8, 96),
    ];

    public static StreamDeckModel? Find(int productId) => Supported.FirstOrDefault(m => m.ProductId == productId);
}

/// <summary>A connected Stream Deck: pictures on its keys, and its key presses.</summary>
public interface IStreamDeckDevice : IDisposable
{
    StreamDeckModel Model { get; }

    /// <summary>A key went down, numbered left to right, top to bottom from 0. Raised on a background thread.</summary>
    event Action<int>? KeyPressed;

    /// <summary>The device was unplugged or stopped answering. Raised on a background thread.</summary>
    event Action? Disconnected;

    void SetBrightness(int percent);

    /// <summary>Shows a JPEG picture, already the model's size and turned the way the device wants it.</summary>
    void SetKeyImage(int key, byte[] jpeg);
}

/// <summary>Finds and opens a Stream Deck; tests use a fake.</summary>
public interface IStreamDeckFinder
{
    /// <summary>The first supported Stream Deck that could be opened, or null.</summary>
    IStreamDeckDevice? Open();
}
