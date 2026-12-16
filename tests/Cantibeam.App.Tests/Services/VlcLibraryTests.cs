using Cantibeam.App.Services;

namespace Cantibeam.App.Tests.Services;

public sealed class VlcLibraryTests
{
    [Fact]
    public void On_macOS_the_first_VLC_app_with_libvlc_is_used()
    {
        var root = Directory.CreateTempSubdirectory("cantibeam-vlcapp-").FullName;
        try
        {
            var empty = Path.Combine(root, "Empty", "VLC.app");
            Directory.CreateDirectory(Path.Combine(empty, "Contents", "MacOS", "lib"));
            var real = Path.Combine(root, "Applications", "VLC.app");
            Directory.CreateDirectory(Path.Combine(real, "Contents", "MacOS", "lib"));
            File.WriteAllText(Path.Combine(real, "Contents", "MacOS", "lib", "libvlc.dylib"), string.Empty);

            Assert.Equal(Path.Combine(real, "Contents", "MacOS"), VlcLibrary.MacFolder([Path.Combine(root, "None.app"), empty, real]));
            Assert.Null(VlcLibrary.MacFolder([empty]));
            Assert.Null(VlcLibrary.MacFolder([]));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
