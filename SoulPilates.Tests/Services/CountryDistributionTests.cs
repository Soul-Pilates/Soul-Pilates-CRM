using FluentAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using SoulPilates.Core.Configuration;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Services;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P3-S05 — `IAnalyticsService.GetCountryDistributionAsync`. Asserts the
/// contract that the `/admin/analytics` "Client geography" card consumes:
/// all-time snapshot (no date filter), descending-by-count rank, shares
/// summing to 1.0, null/empty/whitespace rollup into "Unknown", and the
/// "Unknown sorts last regardless of count" pin.
/// </summary>
[Collection("Mongo")]
public class CountryDistributionTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private AnalyticsService _analytics = null!;

    public CountryDistributionTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"country_dist_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _analytics = new AnalyticsService(_ctx.Database);
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task SeedAsync(string name, string? country)
    {
        var clients = _ctx.GetCollection<Client>("Clients");
        return clients.InsertOneAsync(new Client
        {
            Id = ObjectId.GenerateNewId().ToString(),
            FullName = name,
            CountryOfOrigin = country,
        });
    }

    [Fact]
    public async Task Empty_db_returns_empty_list_not_unknown_row()
    {
        var rows = await _analytics.GetCountryDistributionAsync();

        // Contract: empty universe → empty list. No phantom "Unknown" row
        // with zero share — that would just be UI noise on a fresh studio.
        rows.Should().BeEmpty();
    }

    [Fact]
    public async Task Mixed_countries_rank_descending_with_shares_summing_to_one()
    {
        // 10 clients across four countries: Vietnam=4, USA=3, UK=2, Germany=1.
        for (var i = 0; i < 4; i++) await SeedAsync($"VN-{i}", "Vietnam");
        for (var i = 0; i < 3; i++) await SeedAsync($"US-{i}", "USA");
        for (var i = 0; i < 2; i++) await SeedAsync($"UK-{i}", "UK");
        await SeedAsync("DE-0", "Germany");

        var rows = await _analytics.GetCountryDistributionAsync();

        rows.Should().HaveCount(4);
        rows[0].Country.Should().Be("Vietnam");
        rows[0].ClientCount.Should().Be(4);
        rows[0].Share.Should().Be(0.4000m);
        rows[1].Country.Should().Be("USA");
        rows[1].ClientCount.Should().Be(3);
        rows[2].Country.Should().Be("UK");
        rows[3].Country.Should().Be("Germany");

        // Shares should sum to 1.0 (subject to 4-decimal-place rounding).
        rows.Sum(r => r.Share).Should().Be(1.0m);
    }

    [Fact]
    public async Task Null_empty_and_whitespace_country_collapse_into_single_unknown_row_at_bottom()
    {
        await SeedAsync("VN-0", "Vietnam");
        await SeedAsync("VN-1", "Vietnam");
        await SeedAsync("Null-0", null);
        await SeedAsync("Empty-0", string.Empty);
        await SeedAsync("Space-0", "   ");

        var rows = await _analytics.GetCountryDistributionAsync();

        rows.Should().HaveCount(2);
        rows[0].Country.Should().Be("Vietnam");
        rows[0].ClientCount.Should().Be(2);
        rows[1].Country.Should().Be("Unknown");
        rows[1].ClientCount.Should().Be(3); // null + empty + whitespace all rolled up
        rows.Sum(r => r.Share).Should().Be(1.0m);
    }

    [Fact]
    public async Task Unknown_sorts_last_even_when_its_count_dominates()
    {
        // 5 unknowns, 2 Vietnamese, 1 American. By raw descending-count Unknown
        // would sort first; the contract pins it to the bottom regardless.
        for (var i = 0; i < 5; i++) await SeedAsync($"Mystery-{i}", null);
        await SeedAsync("VN-0", "Vietnam");
        await SeedAsync("VN-1", "Vietnam");
        await SeedAsync("US-0", "USA");

        var rows = await _analytics.GetCountryDistributionAsync();

        rows.Should().HaveCount(3);
        rows[0].Country.Should().Be("Vietnam");
        rows[1].Country.Should().Be("USA");
        rows[2].Country.Should().Be("Unknown");
        rows[2].ClientCount.Should().Be(5);
    }
}
