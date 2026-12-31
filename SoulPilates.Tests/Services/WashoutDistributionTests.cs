using SoulPilates.Persistence.MongoDB;
using FluentAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P2-S03 — washout pipeline + per-owner distributions. Asserts the contract that
/// the future Washout view (P2-S07) and downstream slices (S04-S08) rely on.
/// </summary>
[Collection("Mongo")]
public class WashoutDistributionTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private AccountingService _accounting = null!;
    private OwnerService _owners = null!;
    private SettingsService _settings = null!;
    private IMongoCollection<Invoice> _invoices = null!;
    private IMongoCollection<InvoiceLine> _invoiceLines = null!; // not used; lines are embedded
    private IMongoCollection<Payment> _payments = null!;
    private IMongoCollection<Product> _products = null!;
    private IMongoCollection<MonthlyWashout> _washouts = null!;
    private IMongoCollection<OwnerDistribution> _distributions = null!;

    public WashoutDistributionTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"washout_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _settings = AccountingFixtureServices.Settings(_ctx);
        _owners = AccountingFixtureServices.Owners(_ctx);
        var loans = new OwnerLoanService(_ctx.Database, new SoulPilates.Tests.TestHelpers.NoOpAuditLogger());
        _accounting = AccountingFixtureServices.Accounting(_ctx, _settings, _owners, loans);

        _invoices = _ctx.GetCollection<Invoice>("Invoices");
        _payments = _ctx.GetCollection<Payment>("Payments");
        _products = _ctx.GetCollection<Product>("Products");
        _washouts = _ctx.GetCollection<MonthlyWashout>("MonthlyWashouts");
        _distributions = _ctx.GetCollection<OwnerDistribution>("OwnerDistributions");
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── Helpers ──────────────────────────────────────────────────────────

    private async Task SeedTwoOwnersAsync()
    {
        await _owners.UpsertAsync(new OwnerUpsertRequest
        {
            Name = "Santino", EquitySharePercentage = 49, IsActiveOwner = true,
        });
        await _owners.UpsertAsync(new OwnerUpsertRequest
        {
            Name = "Tuan", EquitySharePercentage = 51, IsActiveOwner = true,
        });
    }

    private async Task<Product> SeedProductAsync(string name, string type)
    {
        var p = new Product { Name = name, Type = type, BasePrice = 100 };
        await _products.InsertOneAsync(p);
        return p;
    }

    private async Task SeedInvoiceAsync(
        DateTime issueDate,
        decimal totalNet,
        string productId,
        string paymentMethod = "CASH")
    {
        var invoice = new Invoice
        {
            InvoiceNumber = $"INV-{Guid.NewGuid():N}",
            // ClientId carries [BsonRepresentation(ObjectId)] so it must be a 24-char hex string,
            // not an arbitrary slug. Use a fresh ObjectId to keep the test self-contained.
            ClientId = MongoDB.Bson.ObjectId.GenerateNewId().ToString(),
            IssueDate = issueDate,
            TotalGross = totalNet,
            TotalNet = totalNet,
            Status = "PAID",
            Lines = new List<InvoiceLine>
            {
                new InvoiceLine { ProductId = productId, Quantity = 1, UnitPrice = totalNet, LineTotal = totalNet },
            },
        };
        await _invoices.InsertOneAsync(invoice);
        await _payments.InsertOneAsync(new Payment
        {
            InvoiceId = invoice.Id!,
            PaymentDate = issueDate,
            AmountPaid = totalNet,
            PaymentMethod = paymentMethod,
        });
    }

    // ── Tests ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Compute_with_default_5_10_85_split_emits_correct_pool()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync("Gold Pack", "PACKAGE");

        // Total revenue 100m VND in March 2026, no expenses, no payroll.
        await SeedInvoiceAsync(new DateTime(2026, 3, 5, 10, 0, 0, DateTimeKind.Utc), 60_000_000m, pkg.Id!);
        await SeedInvoiceAsync(new DateTime(2026, 3, 18, 10, 0, 0, DateTimeKind.Utc), 40_000_000m, pkg.Id!);

        var washout = await _accounting.ComputeMonthlyWashoutAsync(3, 2026);

        washout.TotalSalesRevenue.Should().Be(100_000_000m);
        washout.TotalNetBeforeAllocations.Should().Be(100_000_000m);
        washout.MarketingPercentageApplied.Should().Be(5);
        washout.SavingsPercentageApplied.Should().Be(10);
        washout.OwnersPercentageApplied.Should().Be(85);
        washout.MarketingAllocation.Should().Be(5_000_000m);
        washout.SavingsAllocation.Should().Be(10_000_000m);
        washout.OwnersPool.Should().Be(85_000_000m);
    }

    [Fact]
    public async Task Compute_emits_one_distribution_per_active_owner()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync("Pack", "PACKAGE");
        await SeedInvoiceAsync(new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        await _accounting.ComputeMonthlyWashoutAsync(3, 2026);

        var dists = await _accounting.ListOwnerDistributionsAsync(3, 2026);
        dists.Should().HaveCount(2);
        dists.Select(d => d.EquityShareAtTime).Should().BeEquivalentTo(new[] { 49m, 51m });
        dists.Should().AllSatisfy(d =>
        {
            d.OwnersPoolAmount.Should().Be(85_000_000m);
            var share = 85_000_000m * d.EquityShareAtTime / 100m;
            d.AllocationShare.Should().Be(share);
            d.TotalPayable.Should().Be(share);
            d.PaidStatus.Should().Be("PENDING");
        });
    }

    [Fact]
    public async Task Compute_honours_per_month_override()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync("Pack", "PACKAGE");
        await SeedInvoiceAsync(new DateTime(2026, 3, 5, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        // Override March 2026 to the historical 8/22/70 split.
        await _settings.UpsertAllocationOverrideAsync(new MonthlyAllocationOverride
        {
            Year = 2026, Month = 3,
            MarketingPercentage = 8, SavingsPercentage = 22, OwnersPercentage = 70,
            Note = "Historical Mar 2026",
        });

        var washout = await _accounting.ComputeMonthlyWashoutAsync(3, 2026);

        washout.OwnersPercentageApplied.Should().Be(70);
        washout.OwnersPool.Should().Be(70_000_000m);
        washout.MarketingAllocation.Should().Be(8_000_000m);
        washout.SavingsAllocation.Should().Be(22_000_000m);
    }

    [Fact]
    public async Task Recompute_preserves_paid_status_on_distributions()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync("Pack", "PACKAGE");
        await SeedInvoiceAsync(new DateTime(2026, 3, 5, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        await _accounting.ComputeMonthlyWashoutAsync(3, 2026);
        var firstDists = await _accounting.ListOwnerDistributionsAsync(3, 2026);
        var owner = (await _owners.ListAsync()).Single(o => o.Name == "Santino");
        var santino = firstDists.Single(d => d.OwnerStaffId == owner.StaffId);

        // Admin marks Santino's distribution paid.
        santino.PaidStatus = "PAID";
        santino.PaidAt = DateTime.UtcNow;
        await _distributions.ReplaceOneAsync(d => d.Id == santino.Id, santino);

        // Add another invoice and recompute.
        await SeedInvoiceAsync(new DateTime(2026, 3, 20, 0, 0, 0, DateTimeKind.Utc), 20_000_000m, pkg.Id!);
        await _accounting.ComputeMonthlyWashoutAsync(3, 2026);

        var afterDists = await _accounting.ListOwnerDistributionsAsync(3, 2026);
        afterDists.Should().HaveCount(2);
        var santinoAfter = afterDists.Single(d => d.OwnerStaffId == santino.OwnerStaffId);
        santinoAfter.PaidStatus.Should().Be("PAID", "PaidStatus must survive a recompute");
        // Allocation should be updated to reflect the new pool: 120m × 85% × 49%.
        santinoAfter.AllocationShare.Should().Be(49_980_000m);
    }

    [Fact]
    public async Task Recompute_drops_distributions_for_deactivated_owners()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync("Pack", "PACKAGE");
        await SeedInvoiceAsync(new DateTime(2026, 3, 5, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);
        await _accounting.ComputeMonthlyWashoutAsync(3, 2026);

        // Deactivate Tuan; reset Santino to 100%.
        var roster = await _owners.ListAsync();
        var tuan = roster.First(r => r.Name == "Tuan");
        var santino = roster.First(r => r.Name == "Santino");
        await _owners.UpsertAsync(new OwnerUpsertRequest
        {
            ProfileId = tuan.ProfileId, StaffId = tuan.StaffId, Name = tuan.Name,
            EquitySharePercentage = 50, IsActiveOwner = false,
        });
        await _owners.UpsertAsync(new OwnerUpsertRequest
        {
            ProfileId = santino.ProfileId, StaffId = santino.StaffId, Name = santino.Name,
            EquitySharePercentage = 100, IsActiveOwner = true,
        });

        await _accounting.ComputeMonthlyWashoutAsync(3, 2026);

        var dists = await _accounting.ListOwnerDistributionsAsync(3, 2026);
        dists.Should().HaveCount(1, "Tuan's stale distribution must be removed");
        dists.Single().AllocationShare.Should().Be(85_000_000m);
    }

    [Fact]
    public async Task Recompute_is_blocked_when_locked()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync("Pack", "PACKAGE");
        await SeedInvoiceAsync(new DateTime(2026, 3, 5, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);
        await _accounting.ComputeMonthlyWashoutAsync(3, 2026);

        await _washouts.UpdateOneAsync(
            w => w.Year == 2026 && w.Month == 3,
            Builders<MonthlyWashout>.Update.Set(w => w.Locked, true));

        var act = async () => await _accounting.ComputeMonthlyWashoutAsync(3, 2026);
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*locked*");
    }

    [Fact]
    public async Task Revenue_is_grouped_by_product_type_and_payment_method()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync("Pack", "PACKAGE");
        var merch = await SeedProductAsync("Mat", "MERCHANDISE");
        var dt = new DateTime(2026, 3, 5, 0, 0, 0, DateTimeKind.Utc);
        await SeedInvoiceAsync(dt, 60_000_000m, pkg.Id!, "STRIPE");
        await SeedInvoiceAsync(dt, 30_000_000m, pkg.Id!, "CASH");
        await SeedInvoiceAsync(dt, 10_000_000m, merch.Id!, "CASH");

        var washout = await _accounting.ComputeMonthlyWashoutAsync(3, 2026);

        washout.RevenueByCategory["PACKAGE"].Should().Be(90_000_000m);
        washout.RevenueByCategory["MERCHANDISE"].Should().Be(10_000_000m);
        washout.RevenueByMethod["STRIPE"].Should().Be(60_000_000m);
        washout.RevenueByMethod["CASH"].Should().Be(40_000_000m);
    }

    [Fact]
    public async Task Empty_month_produces_zero_pool_with_no_distribution_rows()
    {
        await SeedTwoOwnersAsync();
        // No invoices.
        var washout = await _accounting.ComputeMonthlyWashoutAsync(4, 2026);

        washout.TotalSalesRevenue.Should().Be(0);
        washout.OwnersPool.Should().Be(0);
        washout.RevenueByCategory.Should().BeEmpty();
        washout.RevenueByMethod.Should().BeEmpty();

        var dists = await _accounting.ListOwnerDistributionsAsync(4, 2026);
        dists.Should().HaveCount(2, "rows are emitted with 0 allocation; admins still see them");
        dists.Should().AllSatisfy(d => d.AllocationShare.Should().Be(0));
    }

    [Fact]
    public async Task Negative_net_propagates_to_owners_pool()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync("Pack", "PACKAGE");
        await SeedInvoiceAsync(new DateTime(2026, 3, 5, 0, 0, 0, DateTimeKind.Utc), 1_000_000m, pkg.Id!);
        // 5m expense pushes the studio into the red.
        await _accounting.LogExpenseAsync(new Expense
        {
            Category = "Rent",
            Description = "March rent",
            Amount = 5_000_000m,
            DateIncurred = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc),
            EnteredByUserId = "u1",
        });

        var washout = await _accounting.ComputeMonthlyWashoutAsync(3, 2026);

        washout.TotalNetBeforeAllocations.Should().Be(-4_000_000m);
        washout.OwnersPool.Should().Be(-4_000_000m);
        // The negative pool flows through: each owner's "share" is a debt.
        var dists = await _accounting.ListOwnerDistributionsAsync(3, 2026);
        dists.Select(d => d.AllocationShare).Should().BeEquivalentTo(new[] { -1_960_000m, -2_040_000m });
    }
}
