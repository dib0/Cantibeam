using Cantibeam.App.Services;

namespace Cantibeam.App.Tests.Services;

/// <summary>The parts of NDI output that work without the NDI runtime.</summary>
public sealed class NdiTests
{
    [Fact]
    public void The_newest_installed_runtime_is_tried_first_and_old_ones_are_found_too()
    {
        var installed = new Dictionary<string, string> { ["NDI_RUNTIME_DIR_V3"] = "ndi3", ["NDI_RUNTIME_DIR_V5"] = "ndi5" };
        var candidates = NdiNative.Candidates(installed.GetValueOrDefault).ToList();
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal([Path.Combine("ndi5", "Processing.NDI.Lib.x64.dll"), Path.Combine("ndi3", "Processing.NDI.Lib.x64.dll"), "Processing.NDI.Lib.x64.dll"], candidates);
        }
        else if (OperatingSystem.IsLinux())
        {
            Assert.Equal(["libndi.so.6", "libndi.so.5", "libndi.so.4", "libndi.so.3", "libndi.so.2", "libndi.so"], candidates);
        }
    }
}
