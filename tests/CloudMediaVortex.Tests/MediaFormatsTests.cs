using MediaManagerService.Infrastructure;

namespace CloudMediaVortex.Tests;

public class MediaFormatsTests
{
    [Theory]
    [InlineData("mp4")]
    [InlineData("webm")]
    [InlineData("WEBM")]
    [InlineData("Jpeg")]
    public void IsSupported_ReturnsTrue_ForKnownFormats(string format) =>
        Assert.True(MediaFormats.IsSupported(format));

    [Theory]
    [InlineData("exe")]
    [InlineData("")]
    [InlineData("gif")]
    public void IsSupported_ReturnsFalse_ForUnknownFormats(string format) =>
        Assert.False(MediaFormats.IsSupported(format));

    [Fact]
    public void Supported_ContainsExpectedFormats()
    {
        Assert.Contains("mp4", MediaFormats.Supported);
        Assert.Contains("webm", MediaFormats.Supported);
        Assert.Contains("mp3", MediaFormats.Supported);
    }
}
