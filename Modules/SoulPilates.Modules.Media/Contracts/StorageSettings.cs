namespace SoulPilates.Modules.Media.Contracts;

/// <summary>
/// Object-storage (S3-compatible) configuration. We default to a local RustFS
/// instance running via docker-compose on non-default ports.
/// </summary>
public class StorageSettings
{
    public string Endpoint { get; set; } = "http://localhost:9100";
    public string Region { get; set; } = "us-east-1";
    public string AccessKey { get; set; } = "";
    public string SecretKey { get; set; } = "";
    public string PublicBucket { get; set; } = "soulpilates-public";

    /// <summary>
    /// Public-facing URL prefix used to build absolute image URLs returned to clients.
    /// In dev this matches the RustFS endpoint; in prod it's typically a reverse-proxied domain.
    /// </summary>
    public string PublicUrlBase { get; set; } = "http://localhost:9100/soulpilates-public";

    public bool ForcePathStyle { get; set; } = true;

    /// <summary>Max edge length (px) for resized images before encoding.</summary>
    public int MaxImageDimensionPx { get; set; } = 1600;

    /// <summary>WebP quality (0-100). 80 is visually lossless for photos.</summary>
    public int WebPQuality { get; set; } = 80;

    /// <summary>Hard cap on raw upload size (bytes). Default 10 MB.</summary>
    public long MaxUploadBytes { get; set; } = 10_485_760;
}
