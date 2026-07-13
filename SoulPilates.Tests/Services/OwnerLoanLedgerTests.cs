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
/// P2-S04 — inter-owner loan ledger. Validates: principal &amp; party invariants,
/// atomic decrement / overpayment rejection, automatic CLOSED transition, and
/// distribution mirroring (lender credit / borrower debit) inside the washout.
/// </summary>
[Collection("Mongo")]
public class OwnerLoanLedgerTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private OwnerLoanService _loans = null!;
    private OwnerService _owners = null!;
    private SettingsService _settings = null!;
    private AccountingService _accounting = null!;
    private IMongoCollection<Invoice> _invoices = null!;
    private IMongoCollection<Payment> _payments = null!;
    private IMongoCollection<Product> _products = null!;
    private IMongoCollection<OwnerDistribution> _distributions = null!;

    public OwnerLoanLedgerTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"loan_tests_{Guid.NewGuid():N}";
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
        _distributions = _ctx.GetCollection<OwnerDistribution>("OwnerDistributions");
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── Helpers ─────────────────────────────────────────────────────────

    private async Task<(string santinoStaffId, string tuanStaffId)> SeedTwoOwnersAsync()
    {
        await _owners.UpsertAsync(new OwnerUpsertRequest
        {
            Name = "Santino", EquitySharePercentage = 50, IsActiveOwner = true,
        });
        await _owners.UpsertAsync(new OwnerUpsertRequest
        {
            Name = "Tuan", EquitySharePercentage = 50, IsActiveOwner = true,
        });
        var roster = await _owners.ListAsync();
        return (roster.First(r => r.Name == "Santino").StaffId,
                roster.First(r => r.Name == "Tuan").StaffId);
    }

    private async Task<Product> SeedProductAsync()
    {
        var p = new Product { Name = "Pack", Type = "PACKAGE", BasePrice = 100 };
        await _products.InsertOneAsync(p);
        return p;
    }

    private async Task SeedInvoiceAsync(DateTime date, decimal totalNet, string productId)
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

    // ── Tests ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Create_rejects_when_lender_equals_borrower()
    {
        var (santino, _) = await SeedTwoOwnersAsync();
        var act = async () => await _loans.CreateAsync(new OwnerLoan
        {
            LenderStaffId = santino, BorrowerStaffId = santino, OriginalPrincipal = 100_000_000m,
        });
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*different*");
    }

    [Fact]
    public async Task Create_rejects_when_either_party_lacks_owner_profile()
    {
        var (santino, _) = await SeedTwoOwnersAsync();
        // Random fresh ObjectId — has no OwnerProfile.
        var randomStaffId = MongoDB.Bson.ObjectId.GenerateNewId().ToString();

        var act = async () => await _loans.CreateAsync(new OwnerLoan
        {
            LenderStaffId = santino, BorrowerStaffId = randomStaffId, OriginalPrincipal = 100_000_000m,
        });
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*owners*");
    }

    [Fact]
    public async Task Create_rejects_non_positive_principal()
    {
        var (santino, tuan) = await SeedTwoOwnersAsync();
        var act = async () => await _loans.CreateAsync(new OwnerLoan
        {
            LenderStaffId = santino, BorrowerStaffId = tuan, OriginalPrincipal = 0,
        });
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*greater than 0*");
    }

    [Fact]
    public async Task Create_initializes_outstanding_to_principal_and_status_open()
    {
        var (santino, tuan) = await SeedTwoOwnersAsync();
        var loan = await _loans.CreateAsync(new OwnerLoan
        {
            LenderStaffId = santino, BorrowerStaffId = tuan,
            OriginalPrincipal = 100_000_000m, Note = "Initial fitout overage",
        });

        loan.OutstandingPrincipal.Should().Be(100_000_000m);
        loan.Status.Should().Be("OPEN");
        loan.ClosedOn.Should().BeNull();
    }

    [Fact]
    public async Task RecordPayment_decrements_outstanding()
    {
        var (santino, tuan) = await SeedTwoOwnersAsync();
        var loan = await _loans.CreateAsync(new OwnerLoan
        {
            LenderStaffId = santino, BorrowerStaffId = tuan, OriginalPrincipal = 100_000_000m,
        });

        var updated = await _loans.RecordPaymentAsync(loan.Id!, 30_000_000m, 2026, 5, "May repayment");

        updated.OutstandingPrincipal.Should().Be(70_000_000m);
        updated.Status.Should().Be("OPEN");
    }

    [Fact]
    public async Task RecordPayment_closes_loan_when_balance_hits_zero()
    {
        var (santino, tuan) = await SeedTwoOwnersAsync();
        var loan = await _loans.CreateAsync(new OwnerLoan
        {
            LenderStaffId = santino, BorrowerStaffId = tuan, OriginalPrincipal = 50_000_000m,
        });

        var closed = await _loans.RecordPaymentAsync(loan.Id!, 50_000_000m, 2026, 5, "Final");

        closed.OutstandingPrincipal.Should().Be(0);
        closed.Status.Should().Be("CLOSED");
        closed.ClosedOn.Should().NotBeNull();
    }

    [Fact]
    public async Task RecordPayment_rejects_overpayment()
    {
        var (santino, tuan) = await SeedTwoOwnersAsync();
        var loan = await _loans.CreateAsync(new OwnerLoan
        {
            LenderStaffId = santino, BorrowerStaffId = tuan, OriginalPrincipal = 50_000_000m,
        });

        var act = async () => await _loans.RecordPaymentAsync(loan.Id!, 50_000_001m, 2026, 5, "");
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*overpay*");
    }

    [Fact]
    public async Task RecordPayment_rejects_after_loan_closed()
    {
        var (santino, tuan) = await SeedTwoOwnersAsync();
        var loan = await _loans.CreateAsync(new OwnerLoan
        {
            LenderStaffId = santino, BorrowerStaffId = tuan, OriginalPrincipal = 10_000_000m,
        });
        await _loans.RecordPaymentAsync(loan.Id!, 10_000_000m, 2026, 5, "");

        var act = async () => await _loans.RecordPaymentAsync(loan.Id!, 1_000_000m, 2026, 6, "");
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*closed*");
    }

    [Fact]
    public async Task Washout_with_no_loans_leaves_LoanAdjustment_at_zero()
    {
        await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedInvoiceAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var dists = await _accounting.ListOwnerDistributionsAsync(5, 2026);
        dists.Should().AllSatisfy(d => d.LoanAdjustment.Should().Be(0));
    }

    [Fact]
    public async Task Washout_mirrors_loan_repayment_between_lender_and_borrower()
    {
        var (santinoStaffId, tuanStaffId) = await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedInvoiceAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        // Santino loaned 100M to Tuan; Tuan repays 5M in May.
        var loan = await _loans.CreateAsync(new OwnerLoan
        {
            LenderStaffId = santinoStaffId, BorrowerStaffId = tuanStaffId,
            OriginalPrincipal = 100_000_000m,
        });
        await _loans.RecordPaymentAsync(loan.Id!, 5_000_000m, 2026, 5, "May");

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);

        var dists = await _accounting.ListOwnerDistributionsAsync(5, 2026);
        var santinoDist = dists.Single(d => d.OwnerStaffId == santinoStaffId);
        var tuanDist = dists.Single(d => d.OwnerStaffId == tuanStaffId);

        // Pool 85M, 50/50 split → each gets 42.5M before loan adjustment.
        santinoDist.AllocationShare.Should().Be(42_500_000m);
        tuanDist.AllocationShare.Should().Be(42_500_000m);

        santinoDist.LoanAdjustment.Should().Be(5_000_000m, "lender is repaid");
        tuanDist.LoanAdjustment.Should().Be(-5_000_000m, "borrower is debited");

        // TotalPayable = AllocationShare + LoanAdjustment.
        santinoDist.TotalPayable.Should().Be(47_500_000m);
        tuanDist.TotalPayable.Should().Be(37_500_000m);
    }

    [Fact]
    public async Task Washout_recompute_re_reads_payments_idempotently()
    {
        var (santinoStaffId, tuanStaffId) = await SeedTwoOwnersAsync();
        var pkg = await SeedProductAsync();
        await SeedInvoiceAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m, pkg.Id!);

        var loan = await _loans.CreateAsync(new OwnerLoan
        {
            LenderStaffId = santinoStaffId, BorrowerStaffId = tuanStaffId,
            OriginalPrincipal = 100_000_000m,
        });
        await _loans.RecordPaymentAsync(loan.Id!, 5_000_000m, 2026, 5, "First");

        await _accounting.ComputeMonthlyWashoutAsync(5, 2026);
        await _accounting.ComputeMonthlyWashoutAsync(5, 2026); // recompute

        var dists = await _accounting.ListOwnerDistributionsAsync(5, 2026);
        dists.Single(d => d.OwnerStaffId == santinoStaffId).LoanAdjustment.Should().Be(5_000_000m);
        dists.Single(d => d.OwnerStaffId == tuanStaffId).LoanAdjustment.Should().Be(-5_000_000m);
    }
}
