using Cantibeam.Portal.Services.Storage;

namespace Cantibeam.Portal.Tests;

public sealed class ContentTypeTests
{
    [Theory]
    [InlineData("image/jpeg", "image/jpeg")]
    [InlineData("Video/MP4; codecs=avc1", "video/mp4")]
    [InlineData("audio/x-ms-wma", "audio/x-ms-wma")]
    [InlineData("application/pdf", "application/pdf")]
    [InlineData("application/vnd.openxmlformats-officedocument.presentationml.presentation", "application/vnd.openxmlformats-officedocument.presentationml.presentation")]
    [InlineData("text/html", "application/octet-stream")]
    [InlineData("image/svg+xml", "application/octet-stream")]
    [InlineData("application/xhtml+xml", "application/octet-stream")]
    [InlineData("application/javascript", "application/octet-stream")]
    [InlineData("image/", "application/octet-stream")]
    [InlineData("image/jp<eg", "application/octet-stream")]
    [InlineData("image", "application/octet-stream")]
    [InlineData("", "application/octet-stream")]
    [InlineData(null, "application/octet-stream")]
    public void Only_plain_media_and_document_types_are_kept(string? given, string kept) =>
        Assert.Equal(kept, OrganisationFiles.SafeContentType(given));

    [Fact]
    public void Overlong_types_are_not_kept() =>
        Assert.Equal("application/octet-stream", OrganisationFiles.SafeContentType("image/" + new string('a', 100)));
}
