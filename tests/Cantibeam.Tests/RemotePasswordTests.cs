using Cantibeam.Core.Settings;

namespace Cantibeam.Tests;

public sealed class RemotePasswordTests
{
    [Fact]
    public void A_hashed_password_verifies_and_is_not_stored_in_plain_text()
    {
        var hash = RemotePassword.Hash("hallelujah");
        Assert.DoesNotContain("hallelujah", hash, StringComparison.Ordinal);
        Assert.True(RemotePassword.Verify("hallelujah", hash));
        Assert.False(RemotePassword.Verify("Hallelujah", hash));
        Assert.NotEqual(hash, RemotePassword.Hash("hallelujah"));
    }

    [Theory]
    [InlineData(null, "pbkdf2-sha256$1000$AAAA$AAAA")]
    [InlineData("x", null)]
    [InlineData("x", "")]
    [InlineData("x", "plain")]
    [InlineData("x", "pbkdf2-sha256$abc$AAAA$AAAA")]
    [InlineData("x", "pbkdf2-sha256$1000$not base64!$AAAA")]
    public void Missing_or_malformed_values_never_verify(string? password, string? stored) =>
        Assert.False(RemotePassword.Verify(password, stored));
}
