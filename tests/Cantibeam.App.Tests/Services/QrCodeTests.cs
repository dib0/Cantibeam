using Cantibeam.App.Services;

namespace Cantibeam.App.Tests.Services;

public class QrCodeTests
{
    [Fact]
    public void An_address_becomes_a_square_png_with_room_for_a_longer_one()
    {
        var png = QrCode.Png("https://192.168.1.20:1113/remote");
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], png[..4]);

        // Width and height from the IHDR chunk: square, 8 pixels per module.
        var width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
        var height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        Assert.Equal(width, height);
        Assert.Equal(0, width % 8);

        var longer = QrCode.Png("https://[fe80::1234:5678:9abc:def0]:1113/remote");
        Assert.True(System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(longer.AsSpan(16)) >= width);
        Assert.Throws<ArgumentException>(() => QrCode.Png(""));
    }
}
