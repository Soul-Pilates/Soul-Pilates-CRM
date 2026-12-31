using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SoulPilates.Modules.Media.Contracts;

/// <summary>
/// Storage abstraction over an S3-compatible backend (RustFS / MinIO / R2 / S3).
/// Image uploads go through <see cref="UploadImageAsync"/>, which performs decode,
/// EXIF-strip, resize (long-edge), and WebP re-encode on the way through.
/// </summary>
public interface IMediaStorage
{
    /// <summary>
    /// Process and upload an image. Re-encodes to WebP and returns the storage key
    /// (e.g. "class-images/{id}.webp"). Resolve to absolute URL via <see cref="PublicUrlFor"/>.
    /// </summary>
    /// <param name="input">Raw input stream (any common image format).</param>
    /// <param name="key">Final storage key (caller controls naming, e.g. "class-images/abc.webp").</param>
    /// <param name="maxDimensionPx">Override for max long-edge resize. Defaults to settings.</param>
    Task<string> UploadImageAsync(Stream input, string key, int? maxDimensionPx = null, CancellationToken ct = default);

    /// <summary>Best-effort delete. Does not throw if the key does not exist.</summary>
    Task DeleteAsync(string key, CancellationToken ct = default);

    /// <summary>Build an absolute public URL for the given key.</summary>
    string PublicUrlFor(string key);

    /// <summary>
    /// Reverse of <see cref="PublicUrlFor"/>. Returns the key fragment if the URL belongs to
    /// our public bucket, otherwise null. Used by replace-on-upload to clean up old keys.
    /// </summary>
    string? KeyFromUrl(string? url);
}
