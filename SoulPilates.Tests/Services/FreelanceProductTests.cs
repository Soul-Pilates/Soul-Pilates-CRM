using FluentAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Configuration;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Migration.Commands;
using SoulPilates.Services;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P3-S13 — Freelance product types.
///
/// Coverage:
///   1. <see cref="ProductImportCommand"/> static helpers (no DB) — <c>MapSheetType</c> +
///      <c>ParseFreelanceTiers</c>: ensures the migration lift (Freelance / Freelance1 are now
///      mapped instead of skipped) and tier-string parser behave per spec.
///   2. <see cref="ProductService"/> whitelist guard — V2 cleanup: FREELANCE_SINGLE and
///      FREELANCE_PACKAGE are now rejected (removed from AllowedProductTypes).
///   3. <see cref="WalletService.DeductCreditAsync"/> — the FREELANCE format works through the same
///      FIFO / low-balance / completed lifecycle as GROUP / PRIVATE.
/// </summary>
[Collection("Mongo")]
public class FreelanceProductTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private InvoiceService _invoiceSvc = null!;
    private WalletService _walletSvc = null!;
    private ProductService _productSvc = null!;

    public FreelanceProductTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"freelance_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        var skuSvc = AccountingFixtureServices.Inventory(_ctx);
        _invoiceSvc = new InvoiceService(_ctx, new NoopRenderer(), new NoopEmail(), skuSvc, new SoulPilates.Tests.TestHelpers.NoOpAuditLogger());
        _walletSvc = new WalletService(_ctx.Database, new SoulPilates.Tests.TestHelpers.NoOpAuditLogger(),
            new ProductService(_ctx.Database), new PackageSessions(_ctx.Database), new ClientDirectory(_ctx.Database));
        _productSvc = new ProductService(_ctx.Database);
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── 1. Migration helpers ──────────────────────────────────────────

    [Theory]
    [InlineData("Freelance")]
    [InlineData("freelance")]
    [InlineData("FREELANCE1")]
    [InlineData("Freelance Package")]
    [InlineData("freelance_package")]
    [InlineData("FreelancePackage")]
    public void MapSheetType_skips_freelance_variants_in_v2(string raw)
    {
        var (mapped, _, skip, skipReason) = ProductImportCommand.MapSheetType(raw);

        skip.Should().BeTrue("V2 skips all freelance sheet types");
        mapped.Should().BeNull();
        skipReason.Should().NotBeNullOrEmpty();
    }

    [Theory]
    [InlineData("class")]
    [InlineData("private")]
    [InlineData("rental")]
    public void MapSheetType_skips_class_types_in_v2(string raw)
    {
        var (mapped, _, skip, skipReason) = ProductImportCommand.MapSheetType(raw);

        skip.Should().BeTrue("V2 skips class/private/rental sheet types");
        mapped.Should().BeNull();
        skipReason.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void ParseFreelanceTiers_returns_empty_list_on_blank_input()
    {
        ProductImportCommand.ParseFreelanceTiers(null).Should().BeEmpty();
        ProductImportCommand.ParseFreelanceTiers("").Should().BeEmpty();
        ProductImportCommand.ParseFreelanceTiers("   ").Should().BeEmpty();
    }

    [Fact]
    public void ParseFreelanceTiers_parses_pairs_dedupes_and_sorts_ascending()
    {
        // Out-of-order, duplicate headcount, one malformed pair (last write should win on the dup).
        var raw = "3:200000;1:250000;6:190000;3:195000;broken;9:175000";

        var tiers = ProductImportCommand.ParseFreelanceTiers(raw);

        tiers.Should().HaveCount(4);
        tiers.Select(t => t.Headcount).Should().BeInAscendingOrder();
        tiers.Should().BeEquivalentTo(new[]
        {
            new ProductImportCommand.FreelanceTier { Headcount = 1, Price = 250_000m },
            new ProductImportCommand.FreelanceTier { Headcount = 3, Price = 195_000m }, // last write wins
            new ProductImportCommand.FreelanceTier { Headcount = 6, Price = 190_000m },
            new ProductImportCommand.FreelanceTier { Headcount = 9, Price = 175_000m },
        });
    }

    [Fact]
    public void ParseFreelanceTiers_drops_invalid_pairs_silently()
    {
        // Each of these should be silently dropped, leaving zero tiers.
        var tiers = ProductImportCommand.ParseFreelanceTiers("0:100000;-1:200000;5:0;abc:200000;5:");
        tiers.Should().BeEmpty();
    }

    // ── 2. ProductService whitelist guard ─────────────────────────────

    [Fact]
    public async Task CreateProductAsync_rejects_FREELANCE_SINGLE_after_v2_cleanup()
    {
        var act = () => _productSvc.CreateProductAsync(new Product
        {
            Name = "Freelance Hourly",
            Type = "FREELANCE_SINGLE",
            BasePrice = 250_000m,
        });

        (await act.Should().ThrowAsync<ArgumentException>())
            .WithMessage("*FREELANCE_SINGLE*not in the allowed set*");
    }

    [Fact]
    public async Task CreateProductAsync_rejects_FREELANCE_PACKAGE_after_v2_cleanup()
    {
        var act = () => _productSvc.CreateProductAsync(new Product
        {
            Name = "Freelance 30-slot",
            Type = "FREELANCE_PACKAGE",
            BasePrice = 7_500_000m,
        });

        (await act.Should().ThrowAsync<ArgumentException>())
            .WithMessage("*FREELANCE_PACKAGE*not in the allowed set*");
    }

    [Fact]
    public async Task CreateProductAsync_rejects_unknown_type_with_argument_exception()
    {
        var act = () => _productSvc.CreateProductAsync(new Product
        {
            Name = "Hologram product",
            Type = "HOLOGRAM",
            BasePrice = 1m,
        });

        (await act.Should().ThrowAsync<ArgumentException>())
            .WithMessage("*HOLOGRAM*not in the allowed set*");
    }

    // ── 3. Wallet lifecycle tests ─────────────────────────────────────
    // These test the FREELANCE wallet Format on ClientPackage directly
    // (not product creation), so they remain valid after V2 cleanup.

    [Fact]
    public async Task DeductCreditAsync_flips_freelance_wallet_to_low_balance_and_stops_being_eligible()
    {
        // The WalletService filter requires Status == "ACTIVE" to consider a wallet for deduction.
        // Once a deduction drops CreditsRemaining to <=2, the status flips to "LOW_BALANCE"
        // and subsequent DeductCreditAsync calls return false (no eligible wallet) — even though
        // there are credits remaining. This is the existing P1-S08 behaviour and we just need to
        // confirm the FREELANCE format participates in it identically.
        var clientId = ObjectId.GenerateNewId().ToString();
        var wallet = new ClientPackage
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ClientId = clientId,
            Format = "FREELANCE",
            TotalCredits = 5,
            CreditsRemaining = 5,
            CreditsUsed = 0,
            Status = "ACTIVE",
            ActivationDate = DateTime.UtcNow.AddDays(-1),
            ExpiryDate = DateTime.UtcNow.AddDays(364),
        };
        await _ctx.GetCollection<ClientPackage>("ClientPackages").InsertOneAsync(wallet);

        // Three deductions: 5 -> 4 -> 3 -> 2. The third one will tip CreditsRemaining to <=2
        // and flip Status to LOW_BALANCE inside the same call.
        for (var i = 0; i < 3; i++)
        {
            var attId = ObjectId.GenerateNewId().ToString();
            (await _walletSvc.DeductCreditAsync(clientId, "FREELANCE", attId)).Should().BeTrue();
        }

        var afterThree = await _ctx.GetCollection<ClientPackage>("ClientPackages")
            .Find(p => p.Id == wallet.Id).FirstAsync();
        afterThree.CreditsRemaining.Should().Be(2);
        afterThree.Status.Should().Be("LOW_BALANCE");

        // Fourth attempt: wallet is LOW_BALANCE so no longer matches the ACTIVE filter -> false.
        (await _walletSvc.DeductCreditAsync(clientId, "FREELANCE", ObjectId.GenerateNewId().ToString()))
            .Should().BeFalse("LOW_BALANCE wallets are excluded by the WalletService ACTIVE-status filter (inherited Phase-1 behaviour)");
    }

    [Fact]
    public async Task DeductCreditAsync_does_not_consume_wallets_of_other_formats()
    {
        // A client owns both a GROUP wallet and a FREELANCE wallet. Asking for FREELANCE
        // must not touch the GROUP wallet — the format filter is the only thing keeping
        // a freelance teacher's slots from being burned on a regular class.
        var clientId = ObjectId.GenerateNewId().ToString();
        var coll = _ctx.GetCollection<ClientPackage>("ClientPackages");
        await coll.InsertOneAsync(new ClientPackage
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ClientId = clientId,
            Format = "GROUP",
            TotalCredits = 10, CreditsRemaining = 10, Status = "ACTIVE",
            ActivationDate = DateTime.UtcNow.AddDays(-1),
            ExpiryDate = DateTime.UtcNow.AddDays(89),
        });
        await coll.InsertOneAsync(new ClientPackage
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ClientId = clientId,
            Format = "FREELANCE",
            TotalCredits = 5, CreditsRemaining = 5, Status = "ACTIVE",
            ActivationDate = DateTime.UtcNow.AddDays(-1),
            ExpiryDate = DateTime.UtcNow.AddDays(364),
        });

        await _walletSvc.DeductCreditAsync(clientId, "FREELANCE", ObjectId.GenerateNewId().ToString());

        var group = await coll.Find(w => w.ClientId == clientId && w.Format == "GROUP").FirstAsync();
        var freelance = await coll.Find(w => w.ClientId == clientId && w.Format == "FREELANCE").FirstAsync();
        group.CreditsRemaining.Should().Be(10, "the FREELANCE deduction must not bleed into the GROUP bucket");
        freelance.CreditsRemaining.Should().Be(4);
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
