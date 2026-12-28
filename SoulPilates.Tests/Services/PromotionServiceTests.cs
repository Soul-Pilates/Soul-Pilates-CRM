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
/// P3-S12 — promo-code service contract tests.
///
/// <para>
/// Pins the validation rules around <see cref="PromotionService.PreviewAsync"/>
/// and the atomic-counter guarantee around
/// <see cref="PromotionService.RedeemAsync"/>. The "no info leak" rule is
/// asserted explicitly: every preview-failure path collapses to the same
/// generic reason string.
/// </para>
/// </summary>
[Collection("Mongo")]
public class PromotionServiceTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private PromotionService _svc = null!;

    private const string GenericInvalidReason = "This code can't be used on this cart.";

    public PromotionServiceTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"promo_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _svc = new PromotionService(_ctx.Database, new InvoiceRedemptions(_ctx.Database));
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<Promotion> SeedAsync(string code, Action<Promotion>? configure = null)
    {
        var promo = new Promotion
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Code = code,
            Type = "PERCENT_OFF",
            Value = 10m,
            IsActive = true,
        };
        configure?.Invoke(promo);
        await _ctx.GetCollection<Promotion>("Promotions").InsertOneAsync(promo);
        return promo;
    }

    // ── PreviewAsync: positive cases ───────────────────────────────────

    [Fact]
    public async Task Preview_valid_percent_code_returns_floored_vnd_discount()
    {
        await SeedAsync("WELCOME10", p => { p.Type = "PERCENT_OFF"; p.Value = 10m; });

        var result = await _svc.PreviewAsync("WELCOME10", subtotalVnd: 500_000, productTypesInCart: new[] { "PACKAGE" }, clientId: null);

        result.IsValid.Should().BeTrue();
        result.Reason.Should().BeNull();
        result.DiscountVnd.Should().Be(50_000m); // 10% of 500k, floored
        result.Label.Should().Contain("%");
    }

    [Fact]
    public async Task Preview_valid_fixed_code_returns_capped_vnd_discount()
    {
        await SeedAsync("FLAT50", p => { p.Type = "FIXED_OFF"; p.Value = 50_000m; });

        // Cart >= value: full discount applies.
        var result1 = await _svc.PreviewAsync("FLAT50", 200_000m, new[] { "MERCH" }, null);
        result1.IsValid.Should().BeTrue();
        result1.DiscountVnd.Should().Be(50_000m);

        // Cart < value: discount clamped to subtotal so invoice never goes negative.
        var result2 = await _svc.PreviewAsync("FLAT50", 30_000m, new[] { "MERCH" }, null);
        result2.IsValid.Should().BeTrue();
        result2.DiscountVnd.Should().Be(30_000m);
    }

    [Fact]
    public async Task Preview_code_lookup_is_case_insensitive_and_trims_whitespace()
    {
        await SeedAsync("WELCOME10", p => { p.Type = "PERCENT_OFF"; p.Value = 10m; });

        var lower = await _svc.PreviewAsync("welcome10", 100_000m, new[] { "PACKAGE" }, null);
        var padded = await _svc.PreviewAsync("  WeLcOmE10  ", 100_000m, new[] { "PACKAGE" }, null);

        lower.IsValid.Should().BeTrue();
        padded.IsValid.Should().BeTrue();
    }

    // ── PreviewAsync: negative cases (all return the SAME generic reason) ──

    [Fact]
    public async Task Preview_returns_generic_reason_for_missing_code()
    {
        var result = await _svc.PreviewAsync("DOES_NOT_EXIST", 100_000m, new[] { "PACKAGE" }, null);

        result.IsValid.Should().BeFalse();
        result.Reason.Should().Be(GenericInvalidReason,
            "the preview endpoint MUST NOT reveal that a code doesn't exist");
        result.PromotionId.Should().BeNull();
        result.DiscountVnd.Should().Be(0);
    }

    [Fact]
    public async Task Preview_rejects_inactive_promo_with_generic_reason()
    {
        await SeedAsync("DEACTIVATED", p => { p.IsActive = false; });

        var result = await _svc.PreviewAsync("DEACTIVATED", 100_000m, new[] { "PACKAGE" }, null);

        result.IsValid.Should().BeFalse();
        result.Reason.Should().Be(GenericInvalidReason);
    }

    [Fact]
    public async Task Preview_rejects_expired_promo_with_generic_reason()
    {
        await SeedAsync("OLD", p =>
        {
            p.ValidFrom = DateTime.UtcNow.AddDays(-30);
            p.ValidUntil = DateTime.UtcNow.AddDays(-1); // expired yesterday
        });

        var result = await _svc.PreviewAsync("OLD", 100_000m, new[] { "PACKAGE" }, null);

        result.IsValid.Should().BeFalse();
        result.Reason.Should().Be(GenericInvalidReason);
    }

    [Fact]
    public async Task Preview_rejects_below_min_subtotal_with_generic_reason()
    {
        await SeedAsync("BIGSPEND", p => { p.MinSubtotalVnd = 1_000_000m; });

        var result = await _svc.PreviewAsync("BIGSPEND", 100_000m, new[] { "PACKAGE" }, null);

        result.IsValid.Should().BeFalse();
        result.Reason.Should().Be(GenericInvalidReason);
    }

    [Fact]
    public async Task Preview_rejects_wrong_product_type_with_generic_reason()
    {
        await SeedAsync("PKGONLY", p =>
        {
            p.EligibleProductTypes = new List<string> { "PACKAGE" };
        });

        // Cart has only MERCH — promo is PACKAGE-only.
        var result = await _svc.PreviewAsync("PKGONLY", 500_000m, new[] { "MERCH" }, null);
        result.IsValid.Should().BeFalse();
        result.Reason.Should().Be(GenericInvalidReason);

        // Cart with PACKAGE present — should pass.
        var ok = await _svc.PreviewAsync("PKGONLY", 500_000m, new[] { "MERCH", "PACKAGE" }, null);
        ok.IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task Preview_rejects_when_max_redemptions_hit_with_generic_reason()
    {
        var promo = await SeedAsync("CAPPED", p =>
        {
            p.MaxRedemptions = 5;
            p.RedeemedCount = 5;
        });

        var result = await _svc.PreviewAsync("CAPPED", 100_000m, new[] { "PACKAGE" }, null);
        result.IsValid.Should().BeFalse();
        result.Reason.Should().Be(GenericInvalidReason);
    }

    [Fact]
    public async Task Preview_rejects_when_per_client_cap_hit_with_generic_reason()
    {
        var promo = await SeedAsync("ONCE_PER_CLIENT", p => { p.MaxRedemptionsPerClient = 1; });
        var clientId = ObjectId.GenerateNewId().ToString();

        // Anonymous (no clientId) — per-client cap is silently skipped, promo applies.
        var anon = await _svc.PreviewAsync("ONCE_PER_CLIENT", 100_000m, new[] { "PACKAGE" }, null);
        anon.IsValid.Should().BeTrue();

        // Same client, first time — applies.
        var first = await _svc.PreviewAsync("ONCE_PER_CLIENT", 100_000m, new[] { "PACKAGE" }, clientId);
        first.IsValid.Should().BeTrue();

        // Simulate a prior redemption by this client.
        await _ctx.GetCollection<PromoRedemption>("PromoRedemptions").InsertOneAsync(new PromoRedemption
        {
            PromotionId = promo.Id!,
            InvoiceId = ObjectId.GenerateNewId().ToString(),
            ClientId = clientId,
            CodeSnapshot = "ONCE_PER_CLIENT",
            RedeemedAt = DateTime.UtcNow,
            DiscountApplied = 10_000m,
        });

        // Second attempt — must now fail with the generic reason.
        var second = await _svc.PreviewAsync("ONCE_PER_CLIENT", 100_000m, new[] { "PACKAGE" }, clientId);
        second.IsValid.Should().BeFalse();
        second.Reason.Should().Be(GenericInvalidReason);
    }

    // ── RedeemAsync ────────────────────────────────────────────────────

    [Fact]
    public async Task Redeem_increments_counter_and_writes_audit_row()
    {
        var promo = await SeedAsync("BASIC", p => { p.MaxRedemptions = 10; });
        var invoiceId = ObjectId.GenerateNewId().ToString();
        var clientId = ObjectId.GenerateNewId().ToString();

        var seedInvoice = new Invoice
        {
            Id = invoiceId,
            InvoiceNumber = "TEST-1",
            ClientId = clientId,
            TotalGross = 100_000m, TotalNet = 100_000m,
            Status = "UNPAID",
        };
        await _ctx.GetCollection<Invoice>("Invoices").InsertOneAsync(seedInvoice);

        var redemption = await _svc.RedeemAsync(promo.Id!, invoiceId, clientId, 10_000m, "BASIC");

        redemption.Should().NotBeNull();
        redemption.DiscountApplied.Should().Be(10_000m);

        // Counter ticked.
        var refreshed = await _svc.GetAsync(promo.Id!);
        refreshed!.RedeemedCount.Should().Be(1);

        // Invoice back-link written.
        var refreshedInvoice = await _ctx.GetCollection<Invoice>("Invoices")
            .Find(i => i.Id == invoiceId).FirstOrDefaultAsync();
        refreshedInvoice.PromoRedemptionId.Should().Be(redemption.Id);
    }

    [Fact]
    public async Task Redeem_refuses_when_counter_already_at_max()
    {
        // Race-safety: pre-populate the counter to the cap so the
        // filter-guarded $inc can't tick further. RedeemAsync must throw.
        var promo = await SeedAsync("EXHAUSTED", p =>
        {
            p.MaxRedemptions = 1;
            p.RedeemedCount = 1;
        });

        var act = () => _svc.RedeemAsync(promo.Id!, ObjectId.GenerateNewId().ToString(),
            ObjectId.GenerateNewId().ToString(), 5_000m, "EXHAUSTED");

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*exhausted by a concurrent sale*");
    }

    [Fact]
    public async Task Redeem_refuses_when_promo_is_inactive()
    {
        var promo = await SeedAsync("PAUSED", p => { p.IsActive = false; });

        var act = () => _svc.RedeemAsync(promo.Id!, ObjectId.GenerateNewId().ToString(),
            ObjectId.GenerateNewId().ToString(), 5_000m, "PAUSED");

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    // ── Create / Update ────────────────────────────────────────────────

    [Fact]
    public async Task Create_normalises_code_and_resets_counter()
    {
        var created = await _svc.CreateAsync(new Promotion
        {
            Code = "  hello20  ",
            Type = "PERCENT_OFF",
            Value = 20m,
            RedeemedCount = 999, // ignored on create
        });

        created.Code.Should().Be("HELLO20");
        created.RedeemedCount.Should().Be(0, "the service must not trust client-supplied counter values");
    }

    [Fact]
    public async Task Create_rejects_duplicate_code()
    {
        await _svc.CreateAsync(new Promotion { Code = "UNIQ", Type = "PERCENT_OFF", Value = 5m });

        var act = () => _svc.CreateAsync(new Promotion { Code = "uniq", Type = "FIXED_OFF", Value = 1000m });

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*already exists*");
    }
}
