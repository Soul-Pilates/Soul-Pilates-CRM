using SoulPilates.Modules.Marketing.Contracts;
using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace SoulPilates.Modules.Marketing.Application;

/// <summary>
/// IP → country resolver backed by the free ip-api.com endpoint, with an
/// in-process cache keyed by IP so we make at most one lookup per distinct
/// address (ip-api allows ~45 req/min unauthenticated — the cache keeps us
/// comfortably under it even under load).
///
/// <para>Registered as a singleton so the cache is shared across requests.
/// Failures are swallowed and return an empty result: geo is a nice-to-have,
/// never a reason to drop a tracking beacon.</para>
/// </summary>
internal class GeoIpResolver : IGeoIpResolver
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<GeoIpResolver> _logger;
    private readonly ConcurrentDictionary<string, GeoResult> _cache = new();

    public GeoIpResolver(IHttpClientFactory httpFactory, ILogger<GeoIpResolver> logger)
    {
        _httpFactory = httpFactory;
        _logger = logger;
    }

    public async Task<GeoResult> ResolveAsync(string? ip, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ip)) return default;

        // Private / loopback ranges never resolve — short-circuit and cache.
        if (IsLocal(ip)) return _cache.GetOrAdd(ip, new GeoResult(null, null));

        if (_cache.TryGetValue(ip, out var cached)) return cached;

        try
        {
            var client = _httpFactory.CreateClient("geoip");
            client.Timeout = TimeSpan.FromSeconds(3);
            var resp = await client.GetFromJsonAsync<IpApiResponse>(
                $"http://ip-api.com/json/{ip}?fields=status,country,countryCode", ct);

            var result = (resp != null && resp.status == "success")
                ? new GeoResult(resp.country, resp.countryCode)
                : default;

            _cache[ip] = result;
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[GeoIp] lookup failed for {Ip}", ip);
            // Cache the miss briefly-ish by storing empty so we don't hammer on every hit.
            _cache[ip] = default;
            return default;
        }
    }

    private static bool IsLocal(string ip) =>
        ip == "::1" || ip.StartsWith("127.") || ip.StartsWith("10.") ||
        ip.StartsWith("192.168.") || ip.StartsWith("172.16.") || ip.StartsWith("172.17.") ||
        ip.StartsWith("172.18.") || ip.StartsWith("172.19.") || ip.StartsWith("172.2") ||
        ip.StartsWith("172.30.") || ip.StartsWith("172.31.");

    private sealed class IpApiResponse
    {
        public string? status { get; set; }
        public string? country { get; set; }
        public string? countryCode { get; set; }
    }
}
