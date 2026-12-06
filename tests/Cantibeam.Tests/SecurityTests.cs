using Cantibeam.Core.Security;

namespace Cantibeam.Tests;

public class SecurityTests
{
    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/evil.dll")]
    [InlineData("..\\evil.txt")]
    [InlineData("a/./b")]
    public void Rejects_path_traversal(string entry) =>
        Assert.Null(SafeArchive.ResolveEntryPath(Path.GetTempPath(), entry));

    [Fact]
    public void Accepts_nested_relative_paths()
    {
        var root = Path.GetTempPath();
        Assert.Equal(Path.GetFullPath(Path.Combine(root, "media", "x.png")), SafeArchive.ResolveEntryPath(root, "media/x.png"));
    }
}
