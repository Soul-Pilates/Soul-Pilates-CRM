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
/// P2-S08 — Stripe routing per owner. Verifies the COMPANY_ACCOUNT default,
/// the exactly-one-active-owner invariant, and the sheet-matching pool
/// re-allocation when OWNER_ROUTED.
/// </summary>
[Collection("Mongo")]
public class StripeRoutingTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private SettingsService _settings = null!;
    private OwnerService _owners = null!;
    private OwnerLoanService _loans = null!;
    private AccountingService _accounting = null!;
    private IMongoCollection<Invoice> _invoices = null!;
    private IMongoCollection<Payment> _payments = null!;
    private IMongoCollection<Product> _products = null!;
    private IMongoCollection<OwnerProfile> _ownerProfiles = null!;

    public StripeRoutingTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"striperouting_tests_{Guid.NewGuid():N}";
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
        _ownerProfiles = _ctx.GetCollection<OwnerProfile>("OwnerProfiles");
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

    private async Task FlagStripeOwnerAsync(string staffId)
    {
        var update = Builders<OwnerProfile>.Update.Set(p => p.ReceivesStripePayouts, true);
        await _ownerProfiles.UpdateOneAsync(p => p.StaffId == staffId, update);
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
            InvoiceId = invoice.Id!, PaymentDate = date, AmountPaid = totalNet, PaymentMethod = "STRIPE",
        });
    }

    private async Task SeedExpenseAsync(int year, int month, string category, decimal amount)
    {
        await _accounting.LogExpenseAsync(new Expense
        {
            DateIncurred = new DateTime(year, month, 15, 0, 0, 0, DateTimeKind.Utc),
            Category = category,
            Description = "Test",
            Amount = amount,
            PaidBy = "COMPANY",
            PaidStatus = "PAID",
            EnteredByUserId = "test-user",
        });
    }

    private async Task SetRoutingAsync(string mode)
    {
        var current = await _settings.GetAsync();
        current.StripeRoutingMode = mode;
        await _settings.UpdateAsync(current);
    }

    // ── Tests ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Default_mode_is_company_account()
    {
        var s = await _settings.GetAsync();
        s.StripeRoutingMode.Should().Be("COMPANY_ACCOUNT");
    }

    [Fact]
    public async Task Set_OWNER_ROUTED_rejects_when_no_owner_flagged()
    {
        await SeedTwoOwnersAsync(); // neither flagged
        var act = async () => await SetRoutingAsync("OWNER_ROUTED");
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*exactly one*");
    }

    [Fact]
    public async Task Set_OWNER_ROUTED_rejects_when_two_owners_flagged()
    {
        var (santino, tuan) = await SeedTwoOwnersAsync();
        await FlagStripeOwnerAsync(santino);
        await FlagStripeOwnerAsync(tuan);
        var act = async () => await SetRoutingAsync("OWNER_ROUTED");
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*found 2*");
    }

    [Fact]
    public async Task Set_OWNER_ROUTED_succeeds_with_exactly_one_owner()
    {
        var (santino, _) = await SeedTwoOwnersAsync();
        await FlagStripeOwnerAsync(santino);
        var act = async () => await SetRoutingAsync("OWNER_ROUTED");
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Set_unrecognised_mode_is_rejected()
    {
        var act = async () => await SetRoutingAsync("BOGUS");
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*COMPANY_ACCOUNT*OWNER_ROUTED*");
    }

    [Fact]
    public async Task Washout_with_company_account_leaves_StripeDeduction_zero()
    {
        await SeedTwoOwnersAsync();
        await SeedRevenueAsync(2026, 5, 10_000_000m);
        await SeedExpenseAsync(2026, 5, "Payment Processing Fees", 250_000m);

        var washout = await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        var dists = await _accounting.ListOwnerDistributionsAsync(5, 2026);

        dists.Should().HaveCount(2);
        dists.Should().OnlyContain(d => d.StripeDeduction == 0);
        // Fee remains inside FixedExpenses.
        washout.TotalFixedExpenses.Should().Be(250_000m);
    }

    [Fact]
    public async Task Washout_with_owner_routed_routes_full_fee_to_chosen_owner()
    {
        var (santino, tuan) = await SeedTwoOwnersAsync();
        await FlagStripeOwnerAsync(santino);
        await SetRoutingAsync("OWNER_ROUTED");
        await SeedRevenueAsync(2026, 5, 10_000_000m);
        await SeedExpenseAsync(2026, 5, "Payment Processing Fees", 250_000m);

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        var dists = await _accounting.ListOwnerDistributionsAsync(5, 2026);
        var santinoDist = dists.Single(d => d.OwnerStaffId == santino);
        var tuanDist = dists.Single(d => d.OwnerStaffId == tuan);

        santinoDist.StripeDeduction.Should().Be(250_000m);
        tuanDist.StripeDeduction.Should().Be(0m);
    }

    [Fact]
    public async Task Washout_with_owner_routed_unfolds_fee_from_FixedExpenses()
    {
        var (santino, _) = await SeedTwoOwnersAsync();
        await FlagStripeOwnerAsync(santino);
        await SetRoutingAsync("OWNER_ROUTED");
        await SeedRevenueAsync(2026, 5, 10_000_000m);
        await SeedExpenseAsync(2026, 5, "Payment Processing Fees", 250_000m);
        await SeedExpenseAsync(2026, 5, "Rent", 1_000_000m);

        var washout = await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        // 1.25M raw expenses, but 250K is routed out → 1M shown in FixedExpenses.
        washout.TotalFixedExpenses.Should().Be(1_000_000m);
        // Pool computed against the gross-of-fee number, so it's bigger than company-account would have produced.
        washout.TotalNetBeforeAllocations.Should().Be(10_000_000m - 1_000_000m); // 9M
    }

    [Fact]
    public async Task Toggle_back_to_company_account_zeroes_StripeDeduction()
    {
        var (santino, _) = await SeedTwoOwnersAsync();
        await FlagStripeOwnerAsync(santino);
        await SetRoutingAsync("OWNER_ROUTED");
        await SeedRevenueAsync(2026, 5, 10_000_000m);
        await SeedExpenseAsync(2026, 5, "Payment Processing Fees", 250_000m);
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        // Now flip back.
        await SetRoutingAsync("COMPANY_ACCOUNT");
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var dists = await _accounting.ListOwnerDistributionsAsync(5, 2026);
        dists.Should().OnlyContain(d => d.StripeDeduction == 0);
    }

    [Fact]
    public async Task Pool_grows_when_owner_routed_vs_company_account()
    {
        // Two scenarios with identical raw data — the OWNER_ROUTED pool should be
        // bigger by exactly the fee × ownersPercentage. Verifies sheet semantics.
        var (santino, _) = await SeedTwoOwnersAsync();
        await FlagStripeOwnerAsync(santino);
        await SeedRevenueAsync(2026, 5, 10_000_000m);
        await SeedExpenseAsync(2026, 5, "Payment Processing Fees", 250_000m);

        // Run COMPANY_ACCOUNT first.
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        var companyWashout = await _accounting.ListOwnerDistributionsAsync(5, 2026);
        var companyPool = companyWashout[0].OwnersPoolAmount;

        // Switch to OWNER_ROUTED.
        await SetRoutingAsync("OWNER_ROUTED");
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        var routedWashout = await _accounting.ListOwnerDistributionsAsync(5, 2026);
        var routedPool = routedWashout[0].OwnersPoolAmount;

        // Owners' pool default is 85% (P2-S01 defaults) → 250K × 0.85 = 212,500 bigger
        (routedPool - companyPool).Should().Be(212_500m);
    }
}
