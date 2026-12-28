using System.Threading;
using System.Threading.Tasks;

namespace SoulPilates.Modules.Marketing.Contracts;

/// <summary>Resolves a client IP to a country. Implementations should cache aggressively.</summary>
public interface IGeoIpResolver
{
    Task<GeoResult> ResolveAsync(string? ip, CancellationToken ct = default);
}

public readonly record struct GeoResult(string? Country, string? CountryCode);
