using FluentAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using SoulPilates.Core.Configuration;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Services;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P2-S12 — Live Investment Payback summary. Asserts the contract that
/// <c>admin/index.astro</c>'s CapEx widget reads. Coverage:
/// empty-DB zero-case, pre-opening-only investment, mixed pre+post + washouts,
/// and the over-recovered case (cumulative profit &gt; initial → negative remaining,
/// raw payback % &gt; 100).
/// </summary>
[Collection("Mongo")]
public class PaybackSummaryTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private AccountingService _accounting = null!;
    private IMongoCollection<CapitalInvestment> _capital = null!;
    private IMongoCollection<MonthlyWashout> _washouts = null!;

    public PaybackSummaryTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"payback_summary_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        var settings = new SettingsService(_ctx);
        var owners = new OwnerService(_ctx);
        var loans = new OwnerLoanService(_ctx, new SoulPilates.Tests.TestHelpers.NoOpAuditLogger());
        _accounting = new AccountingService(_ctx, settings, owners, loans, new SoulPilates.Tests.TestHelpers.NoOpAuditLogger(), new SoulPilates.Tests.TestHelpers.NoOpNotificationPublisher());

        _capital = _ctx.GetCollection<CapitalInvestment>("CapitalInvestments");
        _washouts = _ctx.GetCollection<MonthlyWashout>("MonthlyWashouts");
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── Helpers ──────────────────────────────────────────────────────────

    private Task SeedCapitalAsync(decimal amount, bool isPreOpening, string name = "Asset")
    {
        return _capital.InsertOneAsync(new CapitalInvestment
        {
            AssetName = name,
            PurchaseAmount = amount,
            PurchaseDate = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            DepreciationMonths = 36,
            IsPreOpening = isPreOpening,
        });
    }

    private Task SeedWashoutAsync(int year, int month, decimal netIncome)
    {
        return _washouts.InsertOneAsync(new MonthlyWashout
        {
            Year = year,
            Month = month,
            TotalSalesRevenue = netIncome,    // not consumed by GetPaybackSummaryAsync
            NetIncome = netIncome,
        });
    }

    // ── Tests ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Empty_db_returns_all_zeros()
    {
        var result = await _accounting.GetPaybackSummaryAsync();

        result.InitialInvestmentVnd.Should().Be(0);
        result.PostOpeningCapExVnd.Should().Be(0);
        result.CumulativeNetProfitVnd.Should().Be(0);
        result.InvestmentRemainingVnd.Should().Be(0);
        result.PaybackPercentage.Should().Be(0);
        result.ComputedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Pre_opening_only_populates_initial_investment_and_remaining()
    {
        await SeedCapitalAsync(300_000_000m, isPreOpening: true,  name: "Reformer A");
        await SeedCapitalAsync(200_000_000m, isPreOpening: true,  name: "Mirrors");
        await SeedCapitalAsync(  9_000_000m, isPreOpening: false, name: "Replacement mat"); // post-opening

        var result = await _accounting.GetPaybackSummaryAsync();

        result.InitialInvestmentVnd.Should().Be(500_000_000m);
        result.PostOpeningCapExVnd.Should().Be(9_000_000m);
        result.CumulativeNetProfitVnd.Should().Be(0);
        result.InvestmentRemainingVnd.Should().Be(500_000_000m);
        // No profit yet → 0% recovered.
        result.PaybackPercentage.Should().Be(0);
    }

    [Fact]
    public async Task Pre_opening_plus_washouts_compute_partial_payback()
    {
        await SeedCapitalAsync(500_000_000m, isPreOpening: true);
        // Three historical months of profit, well-bounded by `<= now`.
        await SeedWashoutAsync(2025, 11, 50_000_000m);
        await SeedWashoutAsync(2025, 12, 60_000_000m);
        await SeedWashoutAsync(2026,  1, 90_000_000m);

        var result = await _accounting.GetPaybackSummaryAsync();

        result.InitialInvestmentVnd.Should().Be(500_000_000m);
        result.CumulativeNetProfitVnd.Should().Be(200_000_000m);
        result.InvestmentRemainingVnd.Should().Be(300_000_000m);
        // 200/500 = 40%
        result.PaybackPercentage.Should().Be(40m);
    }

    [Fact]
    public async Task Cumulative_profit_exceeding_initial_yields_negative_remaining_and_over_100_percent()
    {
        await SeedCapitalAsync(100_000_000m, isPreOpening: true);
        await SeedWashoutAsync(2025, 11,  60_000_000m);
        await SeedWashoutAsync(2025, 12,  80_000_000m); // cumulative 140m on a 100m initial

        var result = await _accounting.GetPaybackSummaryAsync();

        result.InitialInvestmentVnd.Should().Be(100_000_000m);
        result.CumulativeNetProfitVnd.Should().Be(140_000_000m);
        result.InvestmentRemainingVnd.Should().Be(-40_000_000m);
        // Raw % is uncapped — the dashboard widget chooses how to display it.
        result.PaybackPercentage.Should().Be(140m);
    }

    [Fact]
    public async Task Future_dated_washouts_are_excluded_from_cumulative_profit()
    {
        await SeedCapitalAsync(100_000_000m, isPreOpening: true);
        // Real, accounted month.
        await SeedWashoutAsync(2025, 6, 30_000_000m);
        // Forward-dated (e.g. 5 years out) — should be skipped, not summed.
        var future = DateTime.UtcNow.AddYears(5);
        await SeedWashoutAsync(future.Year, future.Month, 1_000_000_000m);

        var result = await _accounting.GetPaybackSummaryAsync();

        result.CumulativeNetProfitVnd.Should().Be(30_000_000m);
        result.InvestmentRemainingVnd.Should().Be(70_000_000m);
        result.PaybackPercentage.Should().Be(30m);
    }
}
