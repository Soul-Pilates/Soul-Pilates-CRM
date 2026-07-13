using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SoulPilates.Core.Configuration;

namespace SoulPilates.API.Extensions;

/// <summary>
/// Registers the API's CORS policy in a way that's environment-aware:
///  • Development → permissive <c>AllowAll</c> so the local Astro dev server (typically :4321) can call :8080 freely.
///  • Production  → strict allowlist read from <c>CorsSettings:AllowedOrigins</c>. If the list is empty we fail fast,
///    on the same theory as <see cref="StripeSettings"/>: a silently-mis-configured CORS policy would either lock
///    the SPA out (best case) or open the API to every origin (worst case). Either way, refuse to start.
/// </summary>
public static class SoulPilatesCorsExtensions
{
    public const string PolicyName = "SoulPilatesCors";

    public static IServiceCollection AddSoulPilatesCors(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var corsSettings = configuration.GetSection("CorsSettings").Get<CorsSettings>() ?? new CorsSettings();

        if (corsSettings.AllowedOrigins is null || corsSettings.AllowedOrigins.Length == 0)
        {
            throw new InvalidOperationException(
                "CorsSettings:AllowedOrigins must contain at least one origin in Production. " +
                "Set CorsSettings__AllowedOrigins__0=<your https origin> via env or appsettings.");
        }

        services.AddCors(options =>
        {
            options.AddPolicy(PolicyName, policy =>
            {
                policy.WithOrigins(corsSettings.AllowedOrigins)
                          .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
                          .AllowAnyHeader()
                          .AllowCredentials();
            });
        });

        return services;
    }
}
