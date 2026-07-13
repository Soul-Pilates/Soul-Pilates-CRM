using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Processing;
using SoulPilates.Core.Configuration;
using SoulPilates.Core.Interfaces;

namespace SoulPilates.Services;

/// <summary>
/// S3-compatible media storage backed by RustFS (or any S3 endpoint).
///
/// Pipeline: decode -> strip EXIF -> resize (long-edge, preserve aspect)
/// -> encode WebP q80 -> PUT with immutable cache headers.
/// </summary>
public class MediaStorageService : IMediaStorage
{
    private readonly StorageSettings _settings;
    private readonly IAmazonS3 _s3;
    private readonly ILogger<MediaStorageService> _logger;

    public MediaStorageService(IOptions<StorageSettings> settings, ILogger<MediaStorageService> logger)
    {
        _settings = settings.Value;
        _logger = logger;

        var s3Config = new AmazonS3Config
        {
            ServiceURL = _settings.Endpoint,
            ForcePathStyle = _settings.ForcePathStyle,
            AuthenticationRegion = _settings.Region,
        };

        _s3 = new AmazonS3Client(_settings.AccessKey, _settings.SecretKey, s3Config);
    }

    /// <summary>
    /// Returns <c>true</c> when the configured S3 endpoint uses HTTPS.
    ///
    /// <para>
    /// AWSSDK.S3 v4 added a guard that rejects requests with
    /// <see cref="PutObjectRequest.DisablePayloadSigning"/> = true unless the
    /// transport is HTTPS, raising <c>AmazonClientException: "When
    /// DisablePayloadSigning is true, the request must be sent over HTTPS."</c>
    /// Our local RustFS dev stack runs on plain HTTP, so we leave payload
    /// signing enabled there — RustFS supports SigV4 with payload signing.
    /// In production (HTTPS) we keep the option to opt out of payload
    /// signing for endpoints that mis-handle large chunked uploads.
    /// </para>
    /// </summary>
    private bool IsHttpsEndpoint =>
        Uri.TryCreate(_settings.Endpoint, UriKind.Absolute, out var uri) &&
        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    public async Task<string> UploadImageAsync(Stream input, string key, int? maxDimensionPx = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("Storage key is required", nameof(key));

        var maxDim = maxDimensionPx ?? _settings.MaxImageDimensionPx;

        // Decode
        using var image = await Image.LoadAsync(input, ct);

        // Strip EXIF for privacy + size
        image.Metadata.ExifProfile = null;
        image.Metadata.IptcProfile = null;
        image.Metadata.XmpProfile = null;

        // Resize down only if needed (long-edge, preserve aspect)
        if (image.Width > maxDim || image.Height > maxDim)
        {
            image.Mutate(ctx => ctx.Resize(new ResizeOptions
            {
                Mode = ResizeMode.Max,
                Size = new Size(maxDim, maxDim),
                Sampler = KnownResamplers.Lanczos3,
            }));
        }

        // Encode to WebP
        await using var ms = new MemoryStream();
        var encoder = new WebpEncoder
        {
            Quality = _settings.WebPQuality,
            FileFormat = WebpFileFormatType.Lossy,
        };
        await image.SaveAsync(ms, encoder, ct);
        ms.Position = 0;

        // Capture the payload size before handing the stream to the SDK —
        // AWSSDK.S3 v4 disposes the InputStream after a successful PUT
        // (PutObjectRequest.AutoCloseStream defaults to true). Reading
        // ms.Length post-PUT throws ObjectDisposedException.
        var payloadBytes = ms.Length;

        // PUT
        var put = new PutObjectRequest
        {
            BucketName = _settings.PublicBucket,
            Key = key,
            InputStream = ms,
            ContentType = "image/webp",
            // Only opt out of payload signing on HTTPS endpoints — see
            // IsHttpsEndpoint comment for context. RustFS over HTTP needs
            // signed payloads otherwise AWSSDK.S3 v4 refuses to send.
            DisablePayloadSigning = IsHttpsEndpoint,
            DisableDefaultChecksumValidation = true,
            Headers =
            {
                CacheControl = "public, max-age=31536000, immutable",
            },
        };

        await _s3.PutObjectAsync(put, ct);
        _logger.LogInformation("Uploaded image to {Bucket}/{Key} ({Bytes} bytes)", _settings.PublicBucket, key, payloadBytes);

        return key;
    }

    public async Task DeleteAsync(string key, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        try
        {
            await _s3.DeleteObjectAsync(_settings.PublicBucket, key, ct);
            _logger.LogInformation("Deleted {Bucket}/{Key}", _settings.PublicBucket, key);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to delete {Bucket}/{Key} (continuing)", _settings.PublicBucket, key);
        }
    }

    public string PublicUrlFor(string key) => $"{_settings.PublicUrlBase.TrimEnd('/')}/{key.TrimStart('/')}";

    public string? KeyFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var prefix = _settings.PublicUrlBase.TrimEnd('/') + "/";
        if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        return url.Substring(prefix.Length);
    }
}
