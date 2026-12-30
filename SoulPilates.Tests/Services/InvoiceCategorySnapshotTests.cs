using FluentAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Configuration;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Services;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// Locks the contract that <see cref="InvoiceLine.ProductTypeSnapshot"/> is the
/// authoritative source for revenue-category attribution after sale time.
///
/// <para>
/// Failure mode this guards against: an admin reclassifies a product
/// (e.g. switches "Coconut water" from <c>MERCHANDISE</c> to <c>PACKAGE</c>),
/// and historical washouts then move that revenue from the Merchandise bucket
/// to the Package bucket retroactively. The snapshot field prevents this; this
/// test enforces it.
/// </para>
/// </summary>
[Collection("Mongo")]
public class InvoiceCategorySnapshotTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private InvoiceService _invoiceService = null!;
    private AccountingService _accounting = null!;
    private IMongoCollection<Product> _products = null!;

    public InvoiceCategorySnapshotTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"category_snapshot_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        var settings = AccountingFixtureServices.Settings(_ctx);
        var owners = new OwnerService(_ctx);
        var loans = new OwnerLoanService(_ctx, new SoulPilates.Tests.TestHelpers.NoOpAuditLogger());
        _accounting = AccountingFixtureServices.Accounting(_ctx, settings, owners, loans);

        var skuSvc = new MerchandiseSkuService(_ctx, new SoulPilates.Tests.TestHelpers.NoOpNotificationPublisher());
        _invoiceService = new InvoiceService(
            _ctx,
            new NoopRenderer(),
            new NoopEmail(),
            skuSvc,
            new SoulPilates.Tests.TestHelpers.NoOpAuditLogger());

        _products = _ctx.GetCollection<Product>("Products");
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── Test doubles (kept local so this fixture is independent) ────────

    private sealed class NoopRenderer : SoulPilates.Core.Interfaces.IDocumentRenderer
    {
        public byte[] Render<TModel>(SoulPilates.Core.Interfaces.IRenderableDocument<TModel> document, TModel model)
            => Array.Empty<byte>();
    }

    private sealed class NoopEmail : SoulPilates.Core.Interfaces.IEmailService
    {
        public Task SendGuestBookingConfirmationAsync(string toEmail, string clientName, string bookingReference,
            string className, string instructorName, DateTime classTime, string format,
            string? guestPhone = null, DateTime? endTime = null) => Task.CompletedTask;

        public Task SendBookingConfirmationAsync(string toEmail, string clientName, string bookingReference,
            string className, string instructorName, DateTime classTime, string format,
            DateTime? endTime = null) => Task.CompletedTask;
        public Task SendClassCancelledAsync(string toEmail, string clientName, string className, DateTime classTime)
            => Task.CompletedTask;
        public Task SendClassReminderAsync(string toEmail, string clientName, string bookingReference,
            string className, string instructorName, DateTime classTime, string format,
            DateTime? endTime, string reminderWindow) => Task.CompletedTask;
        public Task SendVerificationEmailAsync(string toEmail, string fullName, string token) => Task.CompletedTask;
        public Task SendReceiptAsync(string toEmail, string clientName,
            SoulPilates.Core.DTOs.InvoiceReceiptModel receipt, byte[] pdfBytes) => Task.CompletedTask;
        public Task SendWaitlistPromotedAsync(string toEmail, string clientName, string bookingReference,
            string className, string instructorName, DateTime classTime, string format,
            DateTime? endTime) => Task.CompletedTask;
        public Task SendGenericAsync(string toEmail, string subject, string heading, string bodyText,
            string? ctaUrl = null, string? ctaLabel = null) => Task.CompletedTask;
        public Task SendPasswordResetEmailAsync(string toEmail, string fullName, string token) => Task.CompletedTask;
        public Task SendActivationEmailAsync(string toEmail, string fullName, string token) => Task.CompletedTask;
        public Task SendReviewRequestAsync(string toEmail, string clientName) => Task.CompletedTask;
        public Task SendBirthdayEmailAsync(string toEmail, string clientName) => Task.CompletedTask;
    public Task SendVipEmailAsync(string toEmail, string clientName) => Task.CompletedTask;
    public Task SendSuperVipEmailAsync(string toEmail, string clientName) => Task.CompletedTask;
    }

    [Fact]
    public async Task Invoice_line_stores_product_type_snapshot_on_create()
    {
        var product = new Product { Name = "Pack", Type = "PACKAGE", BasePrice = 1_000_000m };
        await _products.InsertOneAsync(product);

        var invoice = new Invoice
        {
            ClientId = ObjectId.GenerateNewId().ToString(),
            IssueDate = DateTime.UtcNow,
            Lines = new()
            {
                new InvoiceLine { ProductId = product.Id!, Quantity = 1, UnitPrice = 1_000_000m },
            },
        };

        var saved = await _invoiceService.CreateInvoiceAsync(invoice);

        saved.Lines.Single().ProductTypeSnapshot.Should().Be("PACKAGE");
    }

    [Fact]
    public async Task Revenue_by_category_uses_snapshot_not_live_product_type()
    {
        // Seed: invoice created when product is PACKAGE → washout reports PACKAGE.
        // Then admin reclassifies to MERCHANDISE. Washout RECOMPUTE must STILL
        // report PACKAGE because the line snapshotted the category at sale time.
        var product = new Product { Name = "Switcheroo", Type = "PACKAGE", BasePrice = 500_000m };
        await _products.InsertOneAsync(product);

        var year = 2026; var month = 3;
        var issueDate = new DateTime(year, month, 10, 9, 0, 0, DateTimeKind.Utc);
        var invoice = new Invoice
        {
            ClientId = ObjectId.GenerateNewId().ToString(),
            IssueDate = issueDate,
            Lines = new()
            {
                new InvoiceLine { ProductId = product.Id!, Quantity = 1, UnitPrice = 500_000m },
            },
        };
        invoice = await _invoiceService.CreateInvoiceAsync(invoice);

        // Mark the invoice PAID so the washout's revenue branch picks it up.
        await _ctx.GetCollection<Invoice>("Invoices")
            .UpdateOneAsync(i => i.Id == invoice.Id,
                Builders<Invoice>.Update.Set(i => i.Status, "PAID"));
        await _ctx.GetCollection<Payment>("Payments").InsertOneAsync(new Payment
        {
            InvoiceId = invoice.Id!,
            PaymentDate = issueDate,
            AmountPaid = 500_000m,
            PaymentMethod = "CASH",
        });

        var first = await _accounting.ComputeMonthlyWashoutAsync(month, year);
        first.RevenueByCategory.Should().ContainKey("PACKAGE");
        first.RevenueByCategory["PACKAGE"].Should().Be(500_000m);

        // Admin reclassifies the product after the sale.
        await _products.UpdateOneAsync(p => p.Id == product.Id,
            Builders<Product>.Update.Set(p => p.Type, "MERCHANDISE"));

        // Recompute the same month — historical bucket must NOT move.
        var rerun = await _accounting.ComputeMonthlyWashoutAsync(month, year);
        rerun.RevenueByCategory.Should().ContainKey("PACKAGE");
        rerun.RevenueByCategory["PACKAGE"].Should().Be(500_000m,
            "snapshot must keep the historical category stable after a reclassification");
        rerun.RevenueByCategory.Should().NotContainKey("MERCHANDISE",
            "the live Type change must NOT leak into the historical washout");
    }
}
