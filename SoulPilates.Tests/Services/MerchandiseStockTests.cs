using FluentAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Configuration;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Exceptions;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Migration.Commands;
using SoulPilates.Services;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P3-S14 — Merchandise variant stock management.
///
/// Coverage:
///   1. <see cref="MerchandiseSkuService.TryDeductAsync"/> happy + oversold paths + concurrency.
///   2. <see cref="MerchandiseSkuService.IncrementAsync"/> via stock receipt.
///   3. <see cref="InvoiceService.AddPaymentAsync"/> — stock deduction on PAID, no deduction on PARTIAL,
///      rollback on oversold mid-batch, idempotency latch on re-fire.
///   4. <see cref="MerchandiseSku.Sku"/> persisting through Mongo.
///   5. <see cref="StockReceiptService"/> end-to-end (multi-line shipment).
///   6. <see cref="MerchandiseSkuService.DeleteAsync"/> referential-integrity guard.
///   7. <see cref="ProductImportCommand.BackfillSkusFromVariantsAsync"/> migration backfill semantics.
/// </summary>
[Collection("Mongo")]
public class MerchandiseStockTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private MerchandiseSkuService _skuSvc = null!;
    private StockReceiptService _receiptSvc = null!;
    private InvoiceService _invoiceSvc = null!;

    public MerchandiseStockTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"merch_stock_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _skuSvc = new MerchandiseSkuService(_ctx, new SoulPilates.Tests.TestHelpers.NoOpNotificationPublisher());
        _receiptSvc = new StockReceiptService(_ctx, _skuSvc);
        _invoiceSvc = new InvoiceService(_ctx, new NoopRenderer(), new NoopEmail(), _skuSvc, new SoulPilates.Tests.TestHelpers.NoOpAuditLogger());
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── 1. TryDeductAsync ─────────────────────────────────────────────

    [Fact]
    public async Task TryDeductAsync_HappyPath_DecrementsStock()
    {
        var sku = await _skuSvc.CreateAsync(new MerchandiseSku
        {
            ProductId = ObjectId.GenerateNewId().ToString(),
            VariantColor = "Black", VariantSize = "M",
            StockQuantity = 10,
        });

        var ok = await _skuSvc.TryDeductAsync(sku.Id!, 3);

        ok.Should().BeTrue();
        var after = await _skuSvc.GetByIdAsync(sku.Id!);
        after!.StockQuantity.Should().Be(7);
    }

    [Fact]
    public async Task TryDeductAsync_Oversold_ReturnsFalseAndLeavesStockUntouched()
    {
        var sku = await _skuSvc.CreateAsync(new MerchandiseSku
        {
            ProductId = ObjectId.GenerateNewId().ToString(),
            StockQuantity = 2,
        });

        var ok = await _skuSvc.TryDeductAsync(sku.Id!, 5);

        ok.Should().BeFalse();
        var after = await _skuSvc.GetByIdAsync(sku.Id!);
        after!.StockQuantity.Should().Be(2);
    }

    [Fact]
    public async Task TryDeductAsync_ConcurrentAttempts_OnlyOneWinsWhenStockIsOne()
    {
        var sku = await _skuSvc.CreateAsync(new MerchandiseSku
        {
            ProductId = ObjectId.GenerateNewId().ToString(),
            StockQuantity = 1,
        });

        // Fire 10 concurrent deduct-1 attempts; exactly one should win.
        var tasks = Enumerable.Range(0, 10)
            .Select(_ => _skuSvc.TryDeductAsync(sku.Id!, 1))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        results.Count(r => r).Should().Be(1);
        var after = await _skuSvc.GetByIdAsync(sku.Id!);
        after!.StockQuantity.Should().Be(0);
    }

    // ── 2. IncrementAsync ─────────────────────────────────────────────

    [Fact]
    public async Task IncrementAsync_AddsStock_AndReturnsNewQuantity()
    {
        var sku = await _skuSvc.CreateAsync(new MerchandiseSku
        {
            ProductId = ObjectId.GenerateNewId().ToString(),
            StockQuantity = 5,
        });

        var newQty = await _skuSvc.IncrementAsync(sku.Id!, 12);

        newQty.Should().Be(17);
        var after = await _skuSvc.GetByIdAsync(sku.Id!);
        after!.StockQuantity.Should().Be(17);
    }

    // ── 3. Invoice → stock deduction ──────────────────────────────────

    [Fact]
    public async Task AddPaymentAsync_PaidInvoice_DeductsMerchandiseStock()
    {
        var (product, sku) = await SeedMerchandiseAsync(initialStock: 10);
        var invoice = await CreateInvoiceWithLineAsync(product.Id!, sku.Id!, quantity: 3, unitPrice: 50_000m);

        await _invoiceSvc.AddPaymentAsync(invoice.Id!, new Payment
        {
            AmountPaid = invoice.TotalNet,
            PaymentMethod = "CASH",
            PaymentDate = DateTime.UtcNow,
        });

        var after = await _skuSvc.GetByIdAsync(sku.Id!);
        after!.StockQuantity.Should().Be(7);

        var invoiceAfter = await _ctx.GetCollection<Invoice>("Invoices")
            .Find(i => i.Id == invoice.Id).FirstAsync();
        invoiceAfter.Status.Should().Be("PAID");
        invoiceAfter.StockDeductedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task AddPaymentAsync_PartialInvoice_DoesNotDeductStock()
    {
        var (product, sku) = await SeedMerchandiseAsync(initialStock: 10);
        var invoice = await CreateInvoiceWithLineAsync(product.Id!, sku.Id!, quantity: 3, unitPrice: 50_000m);

        // Pay half — invoice flips to PARTIAL, not PAID, so stock must stay put.
        await _invoiceSvc.AddPaymentAsync(invoice.Id!, new Payment
        {
            AmountPaid = invoice.TotalNet / 2,
            PaymentMethod = "CASH",
            PaymentDate = DateTime.UtcNow,
        });

        var after = await _skuSvc.GetByIdAsync(sku.Id!);
        after!.StockQuantity.Should().Be(10);

        var invoiceAfter = await _ctx.GetCollection<Invoice>("Invoices")
            .Find(i => i.Id == invoice.Id).FirstAsync();
        invoiceAfter.Status.Should().Be("PARTIAL");
        invoiceAfter.StockDeductedAt.Should().BeNull();
    }

    [Fact]
    public async Task AddPaymentAsync_OversoldMidBatch_RollsBackPriorDecrementsAndThrows409()
    {
        var (productA, skuA) = await SeedMerchandiseAsync(initialStock: 10, color: "Black");
        var (productB, skuB) = await SeedMerchandiseAsync(initialStock: 1, color: "Navy");

        // Cart wants 2 of skuA (fine) and 5 of skuB (oversold).
        // Ids sort lexicographically; deduction order is deterministic.
        var lines = new List<InvoiceLine>
        {
            new() { ProductId = productA.Id!, VariantId = skuA.Id!, Quantity = 2, UnitPrice = 50_000m, LineTotal = 100_000m },
            new() { ProductId = productB.Id!, VariantId = skuB.Id!, Quantity = 5, UnitPrice = 80_000m, LineTotal = 400_000m },
        };
        var invoice = await CreateInvoiceWithLinesAsync(lines);

        var act = async () => await _invoiceSvc.AddPaymentAsync(invoice.Id!, new Payment
        {
            AmountPaid = invoice.TotalNet,
            PaymentMethod = "CASH",
            PaymentDate = DateTime.UtcNow,
        });

        await act.Should().ThrowAsync<InsufficientStockException>();

        // Rollback: skuA must be back to 10.
        var afterA = await _skuSvc.GetByIdAsync(skuA.Id!);
        var afterB = await _skuSvc.GetByIdAsync(skuB.Id!);
        afterA!.StockQuantity.Should().Be(10);
        afterB!.StockQuantity.Should().Be(1);
    }

    [Fact]
    public async Task AddPaymentAsync_Idempotent_OnReFire()
    {
        var (product, sku) = await SeedMerchandiseAsync(initialStock: 10);
        var invoice = await CreateInvoiceWithLineAsync(product.Id!, sku.Id!, quantity: 4, unitPrice: 50_000m);

        // First payment → PAID → stock 6.
        await _invoiceSvc.AddPaymentAsync(invoice.Id!, new Payment
        {
            AmountPaid = invoice.TotalNet,
            PaymentMethod = "CASH",
            PaymentDate = DateTime.UtcNow,
        });

        // A second (zero-amount) payment shouldn't double-decrement.
        await _invoiceSvc.AddPaymentAsync(invoice.Id!, new Payment
        {
            AmountPaid = 0m,
            PaymentMethod = "CASH",
            PaymentDate = DateTime.UtcNow,
        });

        var after = await _skuSvc.GetByIdAsync(sku.Id!);
        after!.StockQuantity.Should().Be(6);
    }

    // ── 4. Persistence round-trip ─────────────────────────────────────

    [Fact]
    public async Task MerchandiseSku_Sku_RoundTripsThroughMongo()
    {
        var created = await _skuSvc.CreateAsync(new MerchandiseSku
        {
            ProductId = ObjectId.GenerateNewId().ToString(),
            VariantColor = "Black", VariantSize = "S",
            Sku = "SP-SOCKS-BLK-S",
            StockQuantity = 4,
            ReorderThreshold = 2,
        });

        var read = await _skuSvc.GetByIdAsync(created.Id!);

        read.Should().NotBeNull();
        read!.Sku.Should().Be("SP-SOCKS-BLK-S");
        read.ReorderThreshold.Should().Be(2);
    }

    // ── 5. StockReceiptService ────────────────────────────────────────

    [Fact]
    public async Task StockReceiptService_CreateAsync_FansOutPerLineIncrements()
    {
        var (_, skuA) = await SeedMerchandiseAsync(initialStock: 5);
        var (_, skuB) = await SeedMerchandiseAsync(initialStock: 2);

        var receipt = await _receiptSvc.CreateAsync(new StockReceipt
        {
            VendorName = "Sock Co.",
            ReferenceNumber = "PO-001",
            Lines = new List<StockReceiptLine>
            {
                new() { MerchandiseSkuId = skuA.Id!, QuantityIn = 10 },
                new() { MerchandiseSkuId = skuB.Id!, QuantityIn = 20 },
            },
        });

        receipt.Id.Should().NotBeNullOrEmpty();
        (await _skuSvc.GetByIdAsync(skuA.Id!))!.StockQuantity.Should().Be(15);
        (await _skuSvc.GetByIdAsync(skuB.Id!))!.StockQuantity.Should().Be(22);
    }

    [Fact]
    public async Task StockReceiptService_RejectsEmptyOrInvalidLines()
    {
        var empty = async () => await _receiptSvc.CreateAsync(new StockReceipt());
        await empty.Should().ThrowAsync<ArgumentException>();

        var (_, sku) = await SeedMerchandiseAsync(initialStock: 1);
        var zero = async () => await _receiptSvc.CreateAsync(new StockReceipt
        {
            Lines = new List<StockReceiptLine>
            {
                new() { MerchandiseSkuId = sku.Id!, QuantityIn = 0 },
            },
        });
        await zero.Should().ThrowAsync<ArgumentException>();
    }

    // ── 6. Delete guard ───────────────────────────────────────────────

    [Fact]
    public async Task DeleteAsync_RefusesToRemoveSkuReferencedByInvoice()
    {
        var (product, sku) = await SeedMerchandiseAsync(initialStock: 5);
        await CreateInvoiceWithLineAsync(product.Id!, sku.Id!, quantity: 1, unitPrice: 50_000m);

        var act = async () => await _skuSvc.DeleteAsync(sku.Id!);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*historical invoices*");
    }

    // ── 7. Migration backfill ─────────────────────────────────────────

    [Theory]
    [InlineData(30, 3, new[] { 10, 10, 10 })]
    [InlineData(31, 3, new[] { 11, 10, 10 })] // remainder lands on first variant
    [InlineData(0, 2, new[] { 0, 0 })]
    public void ParseVariantsToSkus_DistributesStockEvenlyWithRemainderOnFirst(
        int totalStock, int variantCount, int[] expected)
    {
        var variants = Enumerable.Range(0, variantCount)
            .Select(i => $"Color{i}")
            .ToList();

        var skus = ProductImportCommand.SplitStockAcrossVariants(totalStock, variants);

        skus.Select(s => s.Stock).Should().Equal(expected);
    }

    // ── Helpers ───────────────────────────────────────────────────────

    private async Task<(Product Product, MerchandiseSku Sku)> SeedMerchandiseAsync(
        int initialStock, string color = "Black", string size = "M")
    {
        var product = new Product
        {
            Name = $"Item-{ObjectId.GenerateNewId()}",
            Type = "MERCHANDISE",
            BasePrice = 50_000m,
            IsActive = true,
            StockQuantity = initialStock,
            Variants = new List<string> { color },
        };
        await _ctx.GetCollection<Product>("Products").InsertOneAsync(product);

        var sku = await _skuSvc.CreateAsync(new MerchandiseSku
        {
            ProductId = product.Id!,
            VariantColor = color,
            VariantSize = size,
            StockQuantity = initialStock,
        });

        return (product, sku);
    }

    private async Task<Invoice> CreateInvoiceWithLineAsync(
        string productId, string skuId, int quantity, decimal unitPrice)
    {
        var lines = new List<InvoiceLine>
        {
            new()
            {
                ProductId = productId,
                VariantId = skuId,
                Quantity = quantity,
                UnitPrice = unitPrice,
                LineTotal = unitPrice * quantity,
            },
        };
        return await CreateInvoiceWithLinesAsync(lines);
    }

    private async Task<Invoice> CreateInvoiceWithLinesAsync(List<InvoiceLine> lines)
    {
        var invoice = new Invoice
        {
            ClientId = ObjectId.GenerateNewId().ToString(),
            IssueDate = DateTime.UtcNow,
            Lines = lines,
        };
        return await _invoiceSvc.CreateInvoiceAsync(invoice);
    }

    // ── Test doubles ──────────────────────────────────────────────────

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
}
