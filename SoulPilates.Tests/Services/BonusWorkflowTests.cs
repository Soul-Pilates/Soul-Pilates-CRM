using FluentAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using SoulPilates.Core.Configuration;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Services;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P2-S06 — Bonus / ad-hoc payout. Validates: input invariants, paid-status
/// lifecycle, owner vs non-owner routing in the fourth washout pass, idempotent
/// recompute, and stale-row pruning when bonuses are deleted.
/// </summary>
[Collection("Mongo")]
public class BonusWorkflowTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private OwnerService _owners = null!;
    private SettingsService _settings = null!;
    private OwnerLoanService _loans = null!;
    private AccountingService _accounting = null!;
    private IMongoCollection<Invoice> _invoices = null!;
    private IMongoCollection<Payment> _payments = null!;
    private IMongoCollection<Product> _products = null!;
    private IMongoCollection<Bonus> _bonuses = null!;

    public BonusWorkflowTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"bonus_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _settings = new SettingsService(_ctx);
        _owners = new OwnerService(_ctx);
        _loans = new OwnerLoanService(_ctx, new SoulPilates.Tests.TestHelpers.NoOpAuditLogger());
        _accounting = new AccountingService(_ctx, _settings, _owners, _loans, new SoulPilates.Tests.TestHelpers.NoOpAuditLogger(), new SoulPilates.Tests.TestHelpers.NoOpNotificationPublisher());

        _invoices = _ctx.GetCollection<Invoice>("Invoices");
        _payments = _ctx.GetCollection<Payment>("Payments");
        _products = _ctx.GetCollection<Product>("Products");
        _bonuses = _ctx.GetCollection<Bonus>("Bonuses");
        return Task.CompletedTask;
    }
    public Task DisposeAsync() => Task.CompletedTask;

    // ── Helpers ────────────────────────────────────────────────────────

    private async Task<(string santino, string tuan)> SeedTwoOwnersAsync()
    {
        await _owners.UpsertAsync(new OwnerUpsertRequest { Name = "Santino", EquitySharePercentage = 49, IsActiveOwner = true });
        await _owners.UpsertAsync(new OwnerUpsertRequest { Name = "Tuan", EquitySharePercentage = 51, IsActiveOwner = true });
        var roster = await _owners.ListAsync();
        return (roster.First(r => r.Name == "Santino").StaffId, roster.First(r => r.Name == "Tuan").StaffId);
    }

    private async Task<Product> SeedProductAsync()
    {
        var p = new Product { Name = "Pack", Type = "PACKAGE", BasePrice = 100 };
        await _products.InsertOneAsync(p);
        return p;
    }

    private async Task SeedRevenueAsync(DateTime date, decimal totalNet, string productId)
    {
        var invoice = new Invoice
        {
            InvoiceNumber = $"INV-{Guid.NewGuid():N}",
            ClientId = MongoDB.Bson.ObjectId.GenerateNewId().ToString(),
            IssueDate = date,
            TotalGross = totalNet,
            TotalNet = totalNet,
            Status = "PAID",
            Lines = new() { new() { ProductId = productId, Quantity = 1, UnitPrice = totalNet, LineTotal = totalNet } },
        };
        await _invoices.InsertOneAsync(invoice);
        await _payments.InsertOneAsync(new Payment
        {
            InvoiceId = invoice.Id!, PaymentDate = date, AmountPaid = totalNet, PaymentMethod = "CASH",
        });
    }

    private static Bonus NewBonus(string name, decimal amount, int month, int year, string? reason = null) => new()
    {
        RecipientStaffName = name,
        Amount = amount,
        Year = year,
        Month = month,
        Reason = reason,
        AuthorisedByUserId = "test-user",
    };

    // ── Tests ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Record_rejects_non_positive_amount()
    {
        var act = async () => await _accounting.RecordBonusAsync(NewBonus("Nhi", 0, 5, 2026));
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*greater than 0*");
    }

    [Fact]
    public async Task Record_rejects_invalid_month()
    {
        var act = async () => await _accounting.RecordBonusAsync(NewBonus("Nhi", 100_000m, 13, 2026));
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*1 and 12*");
    }

    [Fact]
    public async Task Record_initializes_PaidStatus_PENDING()
    {
        var b = await _accounting.RecordBonusAsync(NewBonus("Nhi", 250_000m, 5, 2026, "Extra clients"));
        b.PaidStatus.Should().Be("PENDING");
        b.PaidAt.Should().BeNull();
        b.AuthorisedAt.Should().BeAfter(DateTime.UtcNow.AddSeconds(-5));
    }

    [Fact]
    public async Task MarkPaid_sets_status_and_timestamp()
    {
        var b = await _accounting.RecordBonusAsync(NewBonus("Nhi", 250_000m, 5, 2026));
        var paid = await _accounting.MarkBonusPaidAsync(b.Id!);
        paid.PaidStatus.Should().Be("PAID");
        paid.PaidAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Delete_removes_bonus()
    {
        var b = await _accounting.RecordBonusAsync(NewBonus("Nhi", 250_000m, 5, 2026));
        await _accounting.DeleteBonusAsync(b.Id!);
        var list = await _accounting.ListBonusesByMonthAsync(5, 2026);
        list.Should().BeEmpty();
    }

    [Fact]
    public async Task List_returns_bonuses_for_month_only()
    {
        await _accounting.RecordBonusAsync(NewBonus("Nhi", 250_000m, 5, 2026));
        await _accounting.RecordBonusAsync(NewBonus("Phong", 300_000m, 6, 2026));
        var may = await _accounting.ListBonusesByMonthAsync(5, 2026);
        may.Should().ContainSingle(b => b.RecipientStaffName == "Nhi");
    }

    [Fact]
    public async Task Washout_routes_owner_named_bonus_to_OwnerDistribution()
    {
        var (santino, tuan) = await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedRevenueAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        await _accounting.RecordBonusAsync(NewBonus("Santino", 500_000m, 5, 2026, "Q-end performance"));

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var dists = await _accounting.ListOwnerDistributionsAsync(5, 2026);
        var santinoDist = dists.Single(d => d.OwnerStaffId == santino);
        var tuanDist = dists.Single(d => d.OwnerStaffId == tuan);

        santinoDist.BonusAmount.Should().Be(500_000m);
        santinoDist.TotalPayable.Should().Be(santinoDist.AllocationShare + 500_000m);
        tuanDist.BonusAmount.Should().Be(0);

        // No StaffPayable row for an owner-named recipient.
        var payables = await _accounting.ListStaffPayablesAsync(5, 2026);
        payables.Should().BeEmpty();
    }

    [Fact]
    public async Task Washout_creates_StaffPayable_for_non_owner_bonus()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedRevenueAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        await _accounting.RecordBonusAsync(NewBonus("Nhi", 250_000m, 5, 2026, "Extra clients"));

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var payables = await _accounting.ListStaffPayablesAsync(5, 2026);
        payables.Should().ContainSingle();
        payables[0].StaffName.Should().Be("Nhi");
        payables[0].BonusAmount.Should().Be(250_000m);
        payables[0].ReimbursementAmount.Should().Be(0);
        payables[0].TotalPayable.Should().Be(250_000m);
        payables[0].PaidStatus.Should().Be("PENDING");
    }

    [Fact]
    public async Task Washout_aggregates_multiple_bonuses_for_same_staff()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedRevenueAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        await _accounting.RecordBonusAsync(NewBonus("Phong", 300_000m, 5, 2026, "Filming"));
        await _accounting.RecordBonusAsync(NewBonus("Phong", 100_000m, 5, 2026, "Extra"));

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var payables = await _accounting.ListStaffPayablesAsync(5, 2026);
        payables[0].BonusAmount.Should().Be(400_000m);
    }

    [Fact]
    public async Task Washout_handles_case_insensitive_owner_match()
    {
        var (santino, _) = await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedRevenueAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        await _accounting.RecordBonusAsync(NewBonus("santino", 500_000m, 5, 2026));

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var dists = await _accounting.ListOwnerDistributionsAsync(5, 2026);
        dists.Single(d => d.OwnerStaffId == santino).BonusAmount.Should().Be(500_000m);
        var payables = await _accounting.ListStaffPayablesAsync(5, 2026);
        payables.Should().BeEmpty();
    }

    [Fact]
    public async Task Washout_recompute_re_reads_bonuses_idempotently()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedRevenueAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        await _accounting.RecordBonusAsync(NewBonus("Nhi", 250_000m, 5, 2026));

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026); // recompute

        var payables = await _accounting.ListStaffPayablesAsync(5, 2026);
        payables.Should().ContainSingle();
        payables[0].BonusAmount.Should().Be(250_000m);
    }

    [Fact]
    public async Task Washout_prunes_StaffPayable_when_bonus_deleted()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedRevenueAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        var b = await _accounting.RecordBonusAsync(NewBonus("Nhi", 250_000m, 5, 2026));

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        (await _accounting.ListStaffPayablesAsync(5, 2026)).Should().ContainSingle();

        // Delete the bonus → recompute → row reaped.
        await _accounting.DeleteBonusAsync(b.Id!);
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        (await _accounting.ListStaffPayablesAsync(5, 2026)).Should().BeEmpty();
    }
}
