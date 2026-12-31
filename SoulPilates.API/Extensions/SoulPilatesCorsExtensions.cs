using SoulPilates.API.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace SoulPilates.API.Extensions;

/// <summary>
/// Default to the local Astro server only in Development. Other environments require explicit origins.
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

        var origins = corsSettings.AllowedOrigins.Where(origin => !string.IsNullOrWhiteSpace(origin)).ToArray();
        if (origins.Length == 0 && environment.IsDevelopment())
            origins = ["http://localhost:4321", "http://127.0.0.1:4321"];

        if (origins.Length == 0)
        {
            throw new InvalidOperationException(
                $"CorsSettings:AllowedOrigins must contain at least one origin in {environment.EnvironmentName}. " +
                "Set CorsSettings__AllowedOrigins__0=<your https origin> via env or appsettings.");
        }

        services.AddCors(options =>
        {
            options.AddPolicy(PolicyName, policy =>
            {
                policy.WithOrigins(origins)
                          .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
                          .AllowAnyHeader()
                          .AllowCredentials();
            });
        });

        return services;
    }
}
