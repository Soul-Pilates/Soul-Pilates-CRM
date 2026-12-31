using ImageMagick;
using SoulPilates.Modules.Media.Infrastructure;

namespace SoulPilates.Tests.Modules.Media;

public class WebpConverterTests
{
    [Theory]
    [InlineData(MagickFormat.Jpeg)]
    [InlineData(MagickFormat.Png)]
    [InlineData(MagickFormat.Gif)]
    [InlineData(MagickFormat.WebP)]
    public async Task ConvertsSupportedFormatsAndPreservesAspectRatio(MagickFormat format)
    {
        using var original = new MagickImage(MagickColors.Green, 32, 16);
        using var source = new MemoryStream(original.ToByteArray(format));
        using var output = new MemoryStream();
        await WebpConverter.ConvertAsync(source, output, 12, 80, CancellationToken.None);

        using var image = new MagickImage(output.ToArray());
        Assert.Equal(MagickFormat.WebP, image.Format);
        Assert.Equal(12u, image.Width);
        Assert.Equal(6u, image.Height);
    }

    [Fact]
    public async Task RemovesExifWithoutEnlargingSmallImages()
    {
        using var original = new MagickImage(MagickColors.Red, 8, 12);
        var profile = new ExifProfile();
        profile.SetValue(ExifTag.Artist, "Private name");
        original.SetProfile(profile);
        using var source = new MemoryStream(original.ToByteArray(MagickFormat.Jpeg));
        using var output = new MemoryStream();
        await WebpConverter.ConvertAsync(source, output, 64, 80, CancellationToken.None);

        using var image = new MagickImage(output.ToArray());
        Assert.Null(image.GetExifProfile());
        Assert.Equal(8u, image.Width);
        Assert.Equal(12u, image.Height);
    }

    [Fact]
    public async Task AnimatedGifRetainsBothFramesAfterResize()
    {
        using var original = new MagickImageCollection
        {
            new MagickImage(MagickColors.Red, 16, 32) { AnimationDelay = 20 },
            new MagickImage(MagickColors.Blue, 16, 32) { AnimationDelay = 30 }
        };
        using var source = new MemoryStream(original.ToByteArray(MagickFormat.Gif));
        using var output = new MemoryStream();
        await WebpConverter.ConvertAsync(source, output, 16, 80, CancellationToken.None);

        using var frames = new MagickImageCollection(output.ToArray());
        Assert.Equal(2, frames.Count);
        Assert.All(frames, frame =>
        {
            Assert.Equal(8u, frame.Width);
            Assert.Equal(16u, frame.Height);
        });
    }

    [Fact]
    public async Task RejectsUnsupportedInputBeforeDecoding()
    {
        using var source = new MemoryStream("<svg/>"u8.ToArray());
        using var output = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            WebpConverter.ConvertAsync(source, output, 16, 80, CancellationToken.None));
        Assert.Equal(0, output.Length);
    }
}
