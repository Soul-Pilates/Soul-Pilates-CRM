using SoulPilates.API.Configuration;
using FluentAssertions;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SoulPilates.API.Extensions;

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
    public void Staging_rejects_blank_origins()
    {
        var settings = new Dictionary<string, string?> { ["CorsSettings:AllowedOrigins:0"] = " " };
        var act = () => BuildServices(settings, Environments.Staging);
        act.Should().Throw<InvalidOperationException>().WithMessage("*AllowedOrigins*Staging*");
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("https://dev.example.org", false)]
    public void Development_uses_local_Astro_only_as_a_fallback(string? origin, bool useLocal)
    {
        var settings = new Dictionary<string, string?>();
        if (origin != null) settings["CorsSettings:AllowedOrigins:0"] = origin;
        using var provider = BuildServices(settings, Environments.Development).BuildServiceProvider();
        var policy = provider.GetRequiredService<IOptions<CorsOptions>>().Value
            .GetPolicy(SoulPilatesCorsExtensions.PolicyName)!;

        policy.SupportsCredentials.Should().BeTrue();
        policy.IsOriginAllowed("http://localhost:4321").Should().Be(useLocal);
        policy.IsOriginAllowed("http://127.0.0.1:4321").Should().Be(useLocal);
        policy.IsOriginAllowed("https://dev.example.org").Should().Be(!useLocal);
        policy.IsOriginAllowed("https://unknown.example.org").Should().BeFalse();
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
