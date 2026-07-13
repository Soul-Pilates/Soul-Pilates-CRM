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
/// P2-S05 — payee reimbursement workflow. Validates: settle marks expenses,
/// idempotent re-settle, owner vs non-owner routing, case-insensitive name
/// match, recompute idempotence, and stale-row pruning.
/// </summary>
[Collection("Mongo")]
public class ReimbursementWorkflowTests : IClassFixture<MongoFixture>, IAsyncLifetime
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
    private IMongoCollection<Expense> _expenses = null!;
    private IMongoCollection<StaffPayable> _staffPayables = null!;

    public ReimbursementWorkflowTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"reimb_tests_{Guid.NewGuid():N}";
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
        _expenses = _ctx.GetCollection<Expense>("Expenses");
        _staffPayables = _ctx.GetCollection<StaffPayable>("StaffPayables");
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

    private async Task<Expense> SeedStaffExpenseAsync(string staffName, decimal amount, DateTime date)
    {
        var e = new Expense
        {
            Category = "Studio supplies",
            Description = "Test reimbursement",
            Amount = amount,
            DateIncurred = date,
            PaidBy = "STAFF",
            StaffName = staffName,
            EnteredByUserId = "test",
        };
        await _expenses.InsertOneAsync(e);
        return e;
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

    // ── Tests ──────────────────────────────────────────────────────────

    [Fact]
    public async Task GetOutstanding_returns_only_unsettled_staff_paid_expenses()
    {
        var e1 = await SeedStaffExpenseAsync("Nhi", 200_000m, DateTime.UtcNow);
        var e2 = await SeedStaffExpenseAsync("Nhi", 50_000m, DateTime.UtcNow);
        // Settle one of them.
        await _accounting.SettleReimbursementsAsync("Nhi", new[] { e1.Id! }, 2026, 5, "user-1");

        var outstanding = await _accounting.GetOutstandingReimbursementsAsync("Nhi");
        outstanding.Should().HaveCount(1);
        outstanding[0].Id.Should().Be(e2.Id);
    }

    [Fact]
    public async Task GetOutstanding_is_case_insensitive()
    {
        await SeedStaffExpenseAsync("Nhi", 100_000m, DateTime.UtcNow);
        var byLower = await _accounting.GetOutstandingReimbursementsAsync("nhi");
        var byUpper = await _accounting.GetOutstandingReimbursementsAsync("NHI");
        byLower.Should().HaveCount(1);
        byUpper.Should().HaveCount(1);
    }

    [Fact]
    public async Task Settle_marks_expenses_with_batch_metadata()
    {
        var e = await SeedStaffExpenseAsync("Nhi", 200_000m, DateTime.UtcNow);
        var batch = await _accounting.SettleReimbursementsAsync("Nhi", new[] { e.Id! }, 2026, 5, "user-1");

        batch.ExpenseIds.Should().ContainSingle().Which.Should().Be(e.Id);
        batch.TotalAmount.Should().Be(200_000m);

        var reread = await _expenses.Find(x => x.Id == e.Id).FirstAsync();
        reread.ReimbursementSettled.Should().BeTrue();
        reread.SettledForYear.Should().Be(2026);
        reread.SettledForMonth.Should().Be(5);
        reread.SettledInBatchId.Should().Be(batch.Id);
    }

    [Fact]
    public async Task Settle_skips_already_settled_expense_idempotently()
    {
        var e = await SeedStaffExpenseAsync("Nhi", 200_000m, DateTime.UtcNow);
        await _accounting.SettleReimbursementsAsync("Nhi", new[] { e.Id! }, 2026, 5, "user-1");

        // Second call: should return a batch with no expenses (already settled).
        var batch2 = await _accounting.SettleReimbursementsAsync("Nhi", new[] { e.Id! }, 2026, 6, "user-1");
        batch2.ExpenseIds.Should().BeEmpty();
        batch2.TotalAmount.Should().Be(0);

        // The expense's settle metadata stays anchored to the FIRST settle.
        var reread = await _expenses.Find(x => x.Id == e.Id).FirstAsync();
        reread.SettledForMonth.Should().Be(5);
    }

    [Fact]
    public async Task Settle_with_zero_ids_is_a_noop_batch()
    {
        var batch = await _accounting.SettleReimbursementsAsync("Nhi", Array.Empty<string>(), 2026, 5, "user-1");
        batch.ExpenseIds.Should().BeEmpty();
        batch.TotalAmount.Should().Be(0);
    }

    [Fact]
    public async Task Washout_routes_owner_named_staff_to_OwnerDistribution()
    {
        var (santino, tuan) = await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedRevenueAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        // Santino paid 200K out of pocket.
        var e = await SeedStaffExpenseAsync("Santino", 200_000m, new DateTime(2026, 5, 5, 0, 0, 0, DateTimeKind.Utc));
        await _accounting.SettleReimbursementsAsync("Santino", new[] { e.Id! }, 2026, 5, "user-1");

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var dists = await _accounting.ListOwnerDistributionsAsync(5, 2026);
        var santinoDist = dists.Single(d => d.OwnerStaffId == santino);
        var tuanDist = dists.Single(d => d.OwnerStaffId == tuan);

        santinoDist.ReimbursementAmount.Should().Be(200_000m);
        santinoDist.TotalPayable.Should().Be(santinoDist.AllocationShare + 200_000m);
        tuanDist.ReimbursementAmount.Should().Be(0);

        // No StaffPayable row for an owner-named staff.
        var payables = await _accounting.ListStaffPayablesAsync(5, 2026);
        payables.Should().BeEmpty();
    }

    [Fact]
    public async Task Washout_creates_StaffPayable_for_non_owner_staff()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedRevenueAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        var e = await SeedStaffExpenseAsync("Nhi", 200_000m, new DateTime(2026, 5, 5, 0, 0, 0, DateTimeKind.Utc));
        await _accounting.SettleReimbursementsAsync("Nhi", new[] { e.Id! }, 2026, 5, "user-1");

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var payables = await _accounting.ListStaffPayablesAsync(5, 2026);
        payables.Should().ContainSingle();
        payables[0].StaffName.Should().Be("Nhi");
        payables[0].ReimbursementAmount.Should().Be(200_000m);
        payables[0].TotalPayable.Should().Be(200_000m);
        payables[0].PaidStatus.Should().Be("PENDING");
    }

    [Fact]
    public async Task Washout_aggregates_multiple_settled_expenses_for_same_staff()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedRevenueAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        var e1 = await SeedStaffExpenseAsync("Nhi", 200_000m, new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc));
        var e2 = await SeedStaffExpenseAsync("Nhi", 150_000m, new DateTime(2026, 5, 10, 0, 0, 0, DateTimeKind.Utc));
        await _accounting.SettleReimbursementsAsync("Nhi", new[] { e1.Id!, e2.Id! }, 2026, 5, "user-1");

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var payables = await _accounting.ListStaffPayablesAsync(5, 2026);
        payables[0].ReimbursementAmount.Should().Be(350_000m);
    }

    [Fact]
    public async Task Washout_handles_case_insensitive_name_match_to_owner()
    {
        var (santino, _) = await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedRevenueAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        // "santino" lower-case still matches the active owner record.
        var e = await SeedStaffExpenseAsync("santino", 100_000m, new DateTime(2026, 5, 5, 0, 0, 0, DateTimeKind.Utc));
        await _accounting.SettleReimbursementsAsync("santino", new[] { e.Id! }, 2026, 5, "user-1");

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var dists = await _accounting.ListOwnerDistributionsAsync(5, 2026);
        dists.Single(d => d.OwnerStaffId == santino).ReimbursementAmount.Should().Be(100_000m);
        var payables = await _accounting.ListStaffPayablesAsync(5, 2026);
        payables.Should().BeEmpty();
    }

    [Fact]
    public async Task Washout_unsettled_expenses_do_not_appear_in_payables()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedRevenueAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        await SeedStaffExpenseAsync("Nhi", 200_000m, new DateTime(2026, 5, 5, 0, 0, 0, DateTimeKind.Utc));
        // ↑ NOT settled.

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var payables = await _accounting.ListStaffPayablesAsync(5, 2026);
        payables.Should().BeEmpty();
    }

    [Fact]
    public async Task Washout_recompute_re_reads_settled_set_idempotently()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedRevenueAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        var e = await SeedStaffExpenseAsync("Nhi", 200_000m, new DateTime(2026, 5, 5, 0, 0, 0, DateTimeKind.Utc));
        await _accounting.SettleReimbursementsAsync("Nhi", new[] { e.Id! }, 2026, 5, "user-1");

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026); // recompute

        var payables = await _accounting.ListStaffPayablesAsync(5, 2026);
        payables.Should().ContainSingle();
        payables[0].ReimbursementAmount.Should().Be(200_000m);
    }

    [Fact]
    public async Task Washout_prunes_stale_StaffPayable_when_reimbursement_rolled_back()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedRevenueAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        var e = await SeedStaffExpenseAsync("Nhi", 200_000m, new DateTime(2026, 5, 5, 0, 0, 0, DateTimeKind.Utc));
        await _accounting.SettleReimbursementsAsync("Nhi", new[] { e.Id! }, 2026, 5, "user-1");

        // First compute creates the row.
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        (await _accounting.ListStaffPayablesAsync(5, 2026)).Should().ContainSingle();

        // Roll back the settle (admin-side UPDATE).
        await _expenses.UpdateOneAsync(
            x => x.Id == e.Id,
            Builders<Expense>.Update.Set(x => x.ReimbursementSettled, false));

        // Recompute.
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        (await _accounting.ListStaffPayablesAsync(5, 2026)).Should().BeEmpty();
    }

    [Fact]
    public async Task Washout_preserves_PaidStatus_on_StaffPayable_across_recompute()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedRevenueAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        var e = await SeedStaffExpenseAsync("Nhi", 200_000m, new DateTime(2026, 5, 5, 0, 0, 0, DateTimeKind.Utc));
        await _accounting.SettleReimbursementsAsync("Nhi", new[] { e.Id! }, 2026, 5, "user-1");
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        // Admin marks paid.
        await _staffPayables.UpdateOneAsync(
            s => s.Year == 2026 && s.Month == 5,
            Builders<StaffPayable>.Update
                .Set(s => s.PaidStatus, "PAID")
                .Set(s => s.PaidAt, DateTime.UtcNow));

        // Recompute should preserve PaidStatus.
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        var payables = await _accounting.ListStaffPayablesAsync(5, 2026);
        payables[0].PaidStatus.Should().Be("PAID");
    }
}
