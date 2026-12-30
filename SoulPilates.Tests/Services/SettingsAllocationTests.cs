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
/// P2-S01 — locks in the allocation invariant (sum-to-100), per-month override behaviour,
/// and the service-layer validation that protects downstream washout calculations from
/// silently consuming a misconfigured triple.
/// </summary>
[Collection("Mongo")]
public class SettingsAllocationTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private SettingsService _svc = null!;

    public SettingsAllocationTests(MongoFixture fixture) => _fixture = fixture;

    public async Task InitializeAsync()
    {
        // Each test gets its own isolated DB so the singleton + override collections don't bleed.
        var dbName = $"settings_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        var ctx = new MongoDbContext(options);
        _svc = AccountingFixtureServices.Settings(ctx);
        await Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task First_read_seeds_defaults_5_10_85()
    {
        var s = await _svc.GetAsync();

        s.MarketingSplitPercentage.Should().Be(5);
        s.SavingsSplitPercentage.Should().Be(10);
        s.OwnersSplitPercentage.Should().Be(85);
    }

    [Fact]
    public async Task Update_with_invalid_sum_throws()
    {
        var current = await _svc.GetAsync();
        current.MarketingSplitPercentage = 5;
        current.SavingsSplitPercentage = 10;
        current.OwnersSplitPercentage = 80; // sum = 95 — bad

        var act = async () => await _svc.UpdateAsync(current);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*sum to 100*");
    }

    [Fact]
    public async Task Update_with_negative_percentage_throws()
    {
        var current = await _svc.GetAsync();
        current.MarketingSplitPercentage = -1;

        var act = async () => await _svc.UpdateAsync(current);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*non-negative*");
    }

    [Fact]
    public async Task Update_with_valid_triple_persists()
    {
        var current = await _svc.GetAsync();
        current.MarketingSplitPercentage = 8;
        current.SavingsSplitPercentage = 22;
        current.OwnersSplitPercentage = 70;

        await _svc.UpdateAsync(current);

        var reloaded = await _svc.GetAsync();
        reloaded.MarketingSplitPercentage.Should().Be(8);
        reloaded.SavingsSplitPercentage.Should().Be(22);
        reloaded.OwnersSplitPercentage.Should().Be(70);
    }

    [Fact]
    public async Task Effective_allocation_falls_back_to_global_when_no_override()
    {
        var (m, s, o) = await _svc.GetEffectiveAllocationAsync(2026, 1);
        (m, s, o).Should().Be((5m, 10m, 85m));
    }

    [Fact]
    public async Task Override_takes_precedence_for_its_month_only()
    {
        await _svc.UpsertAllocationOverrideAsync(new MonthlyAllocationOverride
        {
            Year = 2026, Month = 2,
            MarketingPercentage = 8, SavingsPercentage = 22, OwnersPercentage = 70,
            Note = "Q1 marketing push",
        });

        var feb = await _svc.GetEffectiveAllocationAsync(2026, 2);
        var mar = await _svc.GetEffectiveAllocationAsync(2026, 3);

        feb.Should().Be((8m, 22m, 70m));
        mar.Should().Be((5m, 10m, 85m), "March has no override and should fall back to globals");
    }

    [Fact]
    public async Task Override_upsert_is_idempotent_per_month()
    {
        await _svc.UpsertAllocationOverrideAsync(new MonthlyAllocationOverride
        {
            Year = 2026, Month = 2,
            MarketingPercentage = 8, SavingsPercentage = 22, OwnersPercentage = 70,
        });
        await _svc.UpsertAllocationOverrideAsync(new MonthlyAllocationOverride
        {
            Year = 2026, Month = 2,
            MarketingPercentage = 10, SavingsPercentage = 20, OwnersPercentage = 70,
            Note = "revised",
        });

        var rows = await _svc.ListAllocationOverridesAsync();
        rows.Should().HaveCount(1, "second upsert should replace, not insert");
        rows.Single().MarketingPercentage.Should().Be(10);
        rows.Single().Note.Should().Be("revised");
    }

    [Fact]
    public async Task Override_with_invalid_month_throws()
    {
        var act = async () => await _svc.UpsertAllocationOverrideAsync(new MonthlyAllocationOverride
        {
            Year = 2026, Month = 13,
            MarketingPercentage = 5, SavingsPercentage = 10, OwnersPercentage = 85,
        });

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Month must be 1*12*");
    }

    [Fact]
    public async Task Delete_override_removes_row_and_reverts_to_globals()
    {
        var saved = await _svc.UpsertAllocationOverrideAsync(new MonthlyAllocationOverride
        {
            Year = 2026, Month = 2,
            MarketingPercentage = 8, SavingsPercentage = 22, OwnersPercentage = 70,
        });

        await _svc.DeleteAllocationOverrideAsync(saved.Id);

        var feb = await _svc.GetEffectiveAllocationAsync(2026, 2);
        feb.Should().Be((5m, 10m, 85m));
    }
}
