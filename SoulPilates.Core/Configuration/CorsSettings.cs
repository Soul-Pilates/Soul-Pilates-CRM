namespace SoulPilates.Core.Configuration;

/// <summary>
/// Bound from <c>CorsSettings</c> in configuration. In production the allowlist must be non-empty;
/// <see cref="SoulPilates.API.Extensions.CorsServiceCollectionExtensions"/> enforces this fail-fast.
/// </summary>
public class CorsSettings
{
    public string[] AllowedOrigins { get; set; } = Array.Empty<string>();
}
