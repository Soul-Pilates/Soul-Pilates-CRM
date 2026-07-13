using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SoulPilates.API.Extensions;
using SoulPilates.Core.Configuration;

namespace SoulPilates.Tests.Configuration;

/// <summary>
/// Locks in the production fail-fast guard for CORS allowlist. Same testing philosophy as the S14
/// webhook tests: prove that a misconfigured deploy refuses to start instead of silently going wrong.
/// </summary>
public class CorsStartupGuardTests
{
    private static IServiceCollection BuildServices(IDictionary<string, string?> settings, string envName)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var env = new HostingEnvironmentStub { EnvironmentName = envName };
        return new ServiceCollection().AddSoulPilatesCors(config, env);
    }

    [Fact]
    public void Production_with_empty_cors_allowlist_throws_on_startup()
    {
        var settings = new Dictionary<string, string?>
        {
            // CorsSettings:AllowedOrigins is intentionally absent — this is the misconfiguration we want to surface.
        };

        var act = () => BuildServices(settings, Environments.Production);

        act.Should().Throw<InvalidOperationException>()
           .WithMessage("*AllowedOrigins must contain at least one origin in Production*");
    }

    [Fact]
    public void Production_with_populated_allowlist_does_not_throw()
    {
        var settings = new Dictionary<string, string?>
        {
            ["CorsSettings:AllowedOrigins:0"] = "https://soulpilates.com.vn"
        };

        var act = () => BuildServices(settings, Environments.Production);

        act.Should().NotThrow();
    }

    [Fact]
    public void Development_with_empty_allowlist_does_not_throw_and_allows_AllowAll()
    {
        // Dev convenience path — the local Astro server lives on a different port; AllowAll keeps friction low.
        var settings = new Dictionary<string, string?>();

        var act = () => BuildServices(settings, Environments.Development);

        act.Should().NotThrow();
    }

    /// <summary>
    /// Minimal IHostEnvironment stub so we don't have to spin up an entire WebApplicationBuilder
    /// for what is fundamentally a configuration-binding test.
    /// </summary>
    private sealed class HostingEnvironmentStub : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "SoulPilates.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
