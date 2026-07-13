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
/// P2-S11 — multi-month P&L grid. Asserts the contract that <c>admin/pnl.astro</c>
/// reads. Coverage: trailing-12 month windowing, missing-washout zero-fill, COGS
/// aggregation from Expenses (since it isn't denormalised on MonthlyWashout),
/// per-owner distribution rows, year-wrap correctness, and input validation.
/// </summary>
[Collection("Mongo")]
public class PnlGridTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private AccountingService _accounting = null!;
    private OwnerService _owners = null!;
    private SettingsService _settings = null!;
    private IMongoCollection<Invoice> _invoices = null!;
    private IMongoCollection<Payment> _payments = null!;
    private IMongoCollection<Product> _products = null!;
    private IMongoCollection<Expense> _expenses = null!;

    public PnlGridTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"pnl_grid_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _settings = new SettingsService(_ctx);
        _owners = new OwnerService(_ctx);
        var loans = new OwnerLoanService(_ctx, new SoulPilates.Tests.TestHelpers.NoOpAuditLogger());
        _accounting = new AccountingService(_ctx, _settings, _owners, loans, new SoulPilates.Tests.TestHelpers.NoOpAuditLogger(), new SoulPilates.Tests.TestHelpers.NoOpNotificationPublisher());

        _invoices = _ctx.GetCollection<Invoice>("Invoices");
        _payments = _ctx.GetCollection<Payment>("Payments");
        _products = _ctx.GetCollection<Product>("Products");
        _expenses = _ctx.GetCollection<Expense>("Expenses");
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── Helpers ──────────────────────────────────────────────────────────

    private async Task SeedTwoOwnersAsync()
    {
        await _owners.UpsertAsync(new OwnerUpsertRequest
        {
            Name = "Santino", EquitySharePercentage = 50, IsActiveOwner = true,
        });
        await _owners.UpsertAsync(new OwnerUpsertRequest
        {
            Name = "Tuan", EquitySharePercentage = 50, IsActiveOwner = true,
        });
    }

    private async Task<Product> SeedProductAsync(string name, string type)
    {
        var p = new Product { Name = name, Type = type, BasePrice = 100 };
        await _products.InsertOneAsync(p);
        return p;
    }

    private async Task SeedInvoiceAsync(DateTime issueDate, decimal totalNet, string productId, string method = "CASH")
    {
        var invoice = new Invoice
        {
            InvoiceNumber = $"INV-{Guid.NewGuid():N}",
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
            PaymentMethod = method,
        });
    }

    // ── Tests ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Default_12_months_grid_has_12_columns_in_chronological_order()
    {
        await SeedTwoOwnersAsync();
        var grid = await _accounting.GetPnlGridAsync(2026, 3, 12);

        grid.Months.Should().Be(12);
        grid.Columns.Should().HaveCount(12);
        // First column = April 2025 (12 months back from March 2026 inclusive).
        grid.Columns.First().Year.Should().Be(2025);
        grid.Columns.First().Month.Should().Be(4);
        grid.Columns.Last().Year.Should().Be(2026);
        grid.Columns.Last().Month.Should().Be(3);
        grid.StartYear.Should().Be(2025);
        grid.StartMonth.Should().Be(4);
        grid.EndYear.Should().Be(2026);
        grid.EndMonth.Should().Be(3);
    }

    [Fact]
    public async Task Months_with_no_washout_yield_zeroed_columns()
    {
        await SeedTwoOwnersAsync();
        // Compute one washout in March 2026 with revenue.
        var pkg = await SeedProductAsync("Pack", "PACKAGE");
        await SeedInvoiceAsync(new DateTime(2026, 3, 5, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);
        await _accounting.ComputeMonthlyWashoutAsync(3, 2026);

        var grid = await _accounting.GetPnlGridAsync(2026, 3, 12);

        var revenueRow = grid.Rows.Single(r => r.Key == "revenue.total");
        revenueRow.Values.Should().HaveCount(12);
        // Only the last column (March 2026) should be non-zero.
        revenueRow.Values.Take(11).Should().AllBeEquivalentTo(0m);
        revenueRow.Values.Last().Should().Be(100_000_000m);
        revenueRow.Total.Should().Be(100_000_000m);
    }

    [Fact]
    public async Task Cogs_row_aggregates_expenses_typed_cogs_per_month()
    {
        await SeedTwoOwnersAsync();
        // March 2026: 5m of COGS + 1m of OPEX. Only COGS should land in the COGS row.
        await _accounting.LogExpenseAsync(new Expense
        {
            Category = "Supplies",
            Description = "March COGS",
            Amount = 5_000_000m,
            DateIncurred = new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc),
            Type = "COGS",
            EnteredByUserId = "u1",
        });
        await _accounting.LogExpenseAsync(new Expense
        {
            Category = "Rent",
            Description = "March rent",
            Amount = 1_000_000m,
            DateIncurred = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc),
            Type = "OPEX",
            EnteredByUserId = "u1",
        });

        var grid = await _accounting.GetPnlGridAsync(2026, 3, 12);
        var cogsRow = grid.Rows.Single(r => r.Key == "costs.cogs");
        // Stored as a negative (cost row).
        cogsRow.Values.Last().Should().Be(-5_000_000m);
        cogsRow.Total.Should().Be(-5_000_000m);
    }

    [Fact]
    public async Task Per_owner_rows_are_emitted_with_distribution_total_payable()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync("Pack", "PACKAGE");
        await SeedInvoiceAsync(new DateTime(2026, 3, 5, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);
        await _accounting.ComputeMonthlyWashoutAsync(3, 2026);

        var grid = await _accounting.GetPnlGridAsync(2026, 3, 12);

        var ownerRows = grid.Rows.Where(r => r.Group == "OWNER").ToList();
        ownerRows.Should().HaveCount(2);
        // Each owner's March column should equal half the 85m owners pool = 42.5m.
        ownerRows.Should().AllSatisfy(r => r.Values.Last().Should().Be(42_500_000m));
    }

    [Fact]
    public async Task Revenue_split_rows_are_discovered_from_data_and_ordered_by_total()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync("Pack", "PACKAGE");
        var merch = await SeedProductAsync("Mat", "MERCHANDISE");
        var dt = new DateTime(2026, 3, 5, 0, 0, 0, DateTimeKind.Utc);
        await SeedInvoiceAsync(dt, 60_000_000m, pkg.Id!, "STRIPE");
        await SeedInvoiceAsync(dt, 30_000_000m, pkg.Id!, "CASH");
        await SeedInvoiceAsync(dt, 10_000_000m, merch.Id!, "CASH");
        await _accounting.ComputeMonthlyWashoutAsync(3, 2026);

        var grid = await _accounting.GetPnlGridAsync(2026, 3, 12);

        // PACKAGE (90m) should appear before MERCHANDISE (10m) — sorted by total desc.
        var categoryRows = grid.Rows.Where(r => r.Group == "REVENUE_BY_CATEGORY").ToList();
        categoryRows.Select(r => r.Key).Should().ContainInOrder("revenue.category.PACKAGE", "revenue.category.MERCHANDISE");

        // STRIPE (60m) before CASH (40m).
        var methodRows = grid.Rows.Where(r => r.Group == "REVENUE_BY_METHOD").ToList();
        methodRows.Select(r => r.Key).Should().ContainInOrder("revenue.method.STRIPE", "revenue.method.CASH");
    }

    [Fact]
    public async Task Year_wrap_produces_correct_first_column()
    {
        await SeedTwoOwnersAsync();
        // EndMonth=February 2026 → trailing 12 should start at March 2025.
        var grid = await _accounting.GetPnlGridAsync(2026, 2, 12);
        grid.StartYear.Should().Be(2025);
        grid.StartMonth.Should().Be(3);
        grid.Columns.Last().Year.Should().Be(2026);
        grid.Columns.Last().Month.Should().Be(2);
    }

    [Fact]
    public async Task Total_column_equals_sum_of_monthly_values_per_row()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync("Pack", "PACKAGE");
        // Two months of revenue inside the window.
        await SeedInvoiceAsync(new DateTime(2026, 2, 5, 0, 0, 0, DateTimeKind.Utc), 50_000_000m, pkg.Id!);
        await SeedInvoiceAsync(new DateTime(2026, 3, 5, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);
        await _accounting.ComputeMonthlyWashoutAsync(2, 2026);
        await _accounting.ComputeMonthlyWashoutAsync(3, 2026);

        var grid = await _accounting.GetPnlGridAsync(2026, 3, 12);

        var revenueRow = grid.Rows.Single(r => r.Key == "revenue.total");
        revenueRow.Total.Should().Be(150_000_000m);
        revenueRow.Values.Sum().Should().Be(revenueRow.Total);
    }

    [Fact]
    public async Task Invalid_inputs_throw()
    {
        var actInvalidMonth = async () => await _accounting.GetPnlGridAsync(2026, 13, 12);
        await actInvalidMonth.Should().ThrowAsync<InvalidOperationException>().WithMessage("*month*");

        var actTooManyMonths = async () => await _accounting.GetPnlGridAsync(2026, 3, 100);
        await actTooManyMonths.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Months*");
    }
}
