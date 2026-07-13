using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SoulPilates.API.Extensions;
using Xunit;

namespace SoulPilates.Tests.Configuration;

/// <summary>
/// P4-S12: locks in the existing boot-time CORS guard.
///
/// The guard already exists in <c>SoulPilatesCorsExtensions.AddSoulPilatesCors</c>
/// (from a prior phase). This test pins it as a regression safety net so a
/// well-meaning refactor can't accidentally remove it and leave a Production
/// API booting with an empty allow-list.
/// </summary>
public class CorsConfigurationTests
{
    private sealed class FakeEnv : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "";
        public string ApplicationName { get; set; } = "SoulPilates.API";
        public string ContentRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private static IConfiguration EmptyAllowlistConfig() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>())
            .Build();

    private static IConfiguration WithAllowedOrigin(string origin) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CorsSettings:AllowedOrigins:0"] = origin,
            })
            .Build();

    [Fact]
    public void Production_with_empty_allowlist_throws_invalid_operation()
    {
        var services = new ServiceCollection();
        var env = new FakeEnv { EnvironmentName = "Production" };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            services.AddSoulPilatesCors(EmptyAllowlistConfig(), env));

        Assert.Contains("CorsSettings:AllowedOrigins", ex.Message);
    }

    [Fact]
    public void Production_with_populated_allowlist_succeeds()
    {
        var services = new ServiceCollection();
        var env = new FakeEnv { EnvironmentName = "Production" };

        services.AddSoulPilatesCors(WithAllowedOrigin("https://soulpilates.com.vn"), env);

        // Reached without throwing — guard correctly permits.
        Assert.Contains(services, sd => sd.ServiceType.Name.Contains("CorsService", StringComparison.Ordinal));
    }

    [Fact]
    public void Development_with_empty_allowlist_does_not_throw()
    {
        // Dev intentionally permits AllowAnyOrigin via the policy branch; the
        // boot-time guard must NOT fire in this environment.
        var services = new ServiceCollection();
        var env = new FakeEnv { EnvironmentName = "Development" };

        var record = Record.Exception(() =>
            services.AddSoulPilatesCors(EmptyAllowlistConfig(), env));

        Assert.Null(record);
    }
}
