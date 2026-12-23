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
/// P2-S07 — Total Payable per Payee view contracts: lock/unlock, mark-paid
/// (owner + staff), and the WashoutSummary roll-up.
/// </summary>
[Collection("Mongo")]
public class WashoutLockTests : IClassFixture<MongoFixture>, IAsyncLifetime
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

    public WashoutLockTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"washoutlock_tests_{Guid.NewGuid():N}";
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

    private async Task SeedRevenueAsync(int year, int month, decimal totalNet)
    {
        var p = new Product { Name = "Pack", Type = "PACKAGE", BasePrice = totalNet };
        await _products.InsertOneAsync(p);
        var date = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var invoice = new Invoice
        {
            InvoiceNumber = $"INV-{Guid.NewGuid():N}",
            ClientId = MongoDB.Bson.ObjectId.GenerateNewId().ToString(),
            IssueDate = date,
            TotalGross = totalNet,
            TotalNet = totalNet,
            Status = "PAID",
            Lines = new() { new() { ProductId = p.Id!, Quantity = 1, UnitPrice = totalNet, LineTotal = totalNet } },
        };
        await _invoices.InsertOneAsync(invoice);
        await _payments.InsertOneAsync(new Payment
        {
            InvoiceId = invoice.Id!, PaymentDate = date, AmountPaid = totalNet, PaymentMethod = "CASH",
        });
    }

    // ── Tests ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Lock_returns_null_when_no_washout_exists()
    {
        var result = await _accounting.SetWashoutLockAsync(5, 2026, true);
        result.Should().BeNull();
    }

    [Fact]
    public async Task Lock_flips_flag_to_true()
    {
        await SeedTwoOwnersAsync();
        await SeedRevenueAsync(2026, 5, 50_000_000m);
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var result = await _accounting.SetWashoutLockAsync(5, 2026, true);
        result.Should().NotBeNull();
        result!.Locked.Should().BeTrue();
    }

    [Fact]
    public async Task Recompute_throws_when_month_locked()
    {
        await SeedTwoOwnersAsync();
        await SeedRevenueAsync(2026, 5, 50_000_000m);
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        await _accounting.SetWashoutLockAsync(5, 2026, true);

        var act = async () => await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*locked*");
    }

    [Fact]
    public async Task Unlock_allows_recompute_again()
    {
        await SeedTwoOwnersAsync();
        await SeedRevenueAsync(2026, 5, 50_000_000m);
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        await _accounting.SetWashoutLockAsync(5, 2026, true);
        await _accounting.SetWashoutLockAsync(5, 2026, false);

        var act = async () => await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task MarkOwnerDistributionPaid_sets_status_and_timestamp()
    {
        await SeedTwoOwnersAsync();
        await SeedRevenueAsync(2026, 5, 50_000_000m);
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var dists = await _accounting.ListOwnerDistributionsAsync(5, 2026);
        var paid = await _accounting.MarkOwnerDistributionPaidAsync(dists[0].Id!);

        paid.PaidStatus.Should().Be("PAID");
        paid.PaidAt.Should().NotBeNull();
    }

    [Fact]
    public async Task MarkOwnerDistributionPaid_survives_recompute()
    {
        await SeedTwoOwnersAsync();
        await SeedRevenueAsync(2026, 5, 50_000_000m);
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var dists = await _accounting.ListOwnerDistributionsAsync(5, 2026);
        await _accounting.MarkOwnerDistributionPaidAsync(dists[0].Id!);

        // Recompute — the carry-forward in EmitOwnerDistributionsAsync must preserve PaidStatus.
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var fresh = await _accounting.ListOwnerDistributionsAsync(5, 2026);
        var stillPaid = fresh.First(d => d.OwnerStaffId == dists[0].OwnerStaffId);
        stillPaid.PaidStatus.Should().Be("PAID");
    }

    [Fact]
    public async Task MarkStaffPayablePaid_sets_status()
    {
        await SeedTwoOwnersAsync();
        await SeedRevenueAsync(2026, 5, 50_000_000m);
        // Bonus to non-owner → creates a StaffPayable
        await _accounting.RecordBonusAsync(new Bonus
        {
            RecipientStaffName = "Nhi", Amount = 250_000m, Year = 2026, Month = 5,
            AuthorisedByUserId = "test-user",
        });
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var payables = await _accounting.ListStaffPayablesAsync(5, 2026);
        var paid = await _accounting.MarkStaffPayablePaidAsync(payables[0].Id!);

        paid.PaidStatus.Should().Be("PAID");
        paid.PaidAt.Should().NotBeNull();
    }

    [Fact]
    public async Task MarkStaffPayablePaid_survives_recompute_via_carry_forward()
    {
        await SeedTwoOwnersAsync();
        await SeedRevenueAsync(2026, 5, 50_000_000m);
        await _accounting.RecordBonusAsync(new Bonus
        {
            RecipientStaffName = "Phong", Amount = 300_000m, Year = 2026, Month = 5,
            AuthorisedByUserId = "test-user",
        });
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var payables = await _accounting.ListStaffPayablesAsync(5, 2026);
        await _accounting.MarkStaffPayablePaidAsync(payables[0].Id!);

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026); // recompute

        var fresh = await _accounting.ListStaffPayablesAsync(5, 2026);
        fresh.Single().PaidStatus.Should().Be("PAID");
    }

    [Fact]
    public async Task Summary_returns_washout_distributions_payables_and_loans()
    {
        var (santino, tuan) = await SeedTwoOwnersAsync();
        await SeedRevenueAsync(2026, 5, 50_000_000m);
        await _accounting.RecordBonusAsync(new Bonus
        {
            RecipientStaffName = "Nhi", Amount = 100_000m, Year = 2026, Month = 5,
            AuthorisedByUserId = "test-user",
        });
        await _loans.CreateAsync(new OwnerLoan
        {
            LenderStaffId = santino,
            BorrowerStaffId = tuan,
            OriginalPrincipal = 5_000_000m,
            OutstandingPrincipal = 5_000_000m,
        });
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var summary = await _accounting.GetWashoutSummaryAsync(5, 2026);

        summary.Washout.Should().NotBeNull();
        summary.Distributions.Should().HaveCount(2);
        summary.StaffPayables.Should().ContainSingle(s => s.StaffName == "Nhi");
        summary.OutstandingLoans.Should().ContainSingle();
    }

    [Fact]
    public async Task Summary_returns_empty_shell_when_no_washout_yet()
    {
        var summary = await _accounting.GetWashoutSummaryAsync(5, 2026);

        summary.Washout.Should().BeNull();
        summary.Distributions.Should().BeEmpty();
        summary.StaffPayables.Should().BeEmpty();
        summary.OutstandingLoans.Should().BeEmpty();
    }

    [Fact]
    public async Task Compute_drops_the_unpaid_staff_row_of_someone_who_is_now_an_owner()
    {
        await SeedTwoOwnersAsync();
        var payables = _ctx.GetCollection<StaffPayable>("StaffPayables");
        StaffPayable Row(string name, int month, string status) => new()
        {
            StaffName = name, Year = 2026, Month = month,
            CommissionAmount = 1_000_000m, TotalPayable = 1_000_000m, PaidStatus = status,
        };
        await payables.InsertManyAsync(new[]
        {
            Row("Santino", 5, "PENDING"), // left over from before Santino became an owner
            Row("Nhi", 5, "PENDING"),     // not an owner: keeps their row
            Row("Santino", 6, "PAID"),    // money already sent: stays on record
        });

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        await _accounting.ComputeMonthlyWashoutAsync(6, 2026);

        var may = (await _accounting.GetWashoutSummaryAsync(5, 2026)).StaffPayables;
        may.Should().ContainSingle(s => s.StaffName == "Nhi");
        may.Should().NotContain(s => s.StaffName == "Santino");
        var june = (await _accounting.GetWashoutSummaryAsync(6, 2026)).StaffPayables;
        june.Should().ContainSingle(s => s.StaffName == "Santino" && s.PaidStatus == "PAID");
    }
}
