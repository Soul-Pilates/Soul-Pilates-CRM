using ImageMagick;

namespace SoulPilates.Modules.Media.Infrastructure;

internal static class WebpConverter
{
    internal static async Task ConvertAsync(Stream input, Stream output, int maxDimension, int quality, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDimension);
        // Buffer non-seekable uploads and select only the raster decoders supported by the API.
        using var source = new MemoryStream();
        await input.CopyToAsync(source, ct);
        var format = DetectFormat(source.GetBuffer().AsSpan(0, (int)source.Length));
        source.Position = 0;

        using var frames = new MagickImageCollection();
        await frames.ReadAsync(source, new MagickReadSettings { Format = format }, ct);
        if (frames.Count > 1) frames.Coalesce();

        var bounds = new MagickGeometry((uint)maxDimension, (uint)maxDimension) { Greater = true };
        foreach (var frame in frames)
        {
            ct.ThrowIfCancellationRequested();
            frame.Strip();
            if (frame.Width > maxDimension || frame.Height > maxDimension)
            {
                frame.FilterType = FilterType.Lanczos;
                frame.Resize(bounds);
                frame.ResetPage();
            }
            frame.Quality = (uint)Math.Clamp(quality, 0, 100);
            frame.Settings.SetDefine(MagickFormat.WebP, "lossless", "false");
        }
        await frames.WriteAsync(output, MagickFormat.WebP, ct);
    }

    private static MagickFormat DetectFormat(ReadOnlySpan<byte> bytes)
    {
        if (bytes is [0xff, 0xd8, 0xff, ..]) return MagickFormat.Jpeg;
        if (bytes is [0x89, 0x50, 0x4e, 0x47, 13, 10, 26, 10, ..]) return MagickFormat.Png;
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8)) return MagickFormat.Gif;
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8))
            return MagickFormat.WebP;
        throw new InvalidDataException("Expected a JPEG, PNG, GIF or WebP image.");
    }
}
