using SoulPilates.Modules.Marketing.Contracts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MongoDB.Driver;

namespace SoulPilates.Modules.Marketing.Application;

/// <summary>
/// Customer-entered promo-code lifecycle. See <see cref="IPromotionService"/>.
///
/// <para>
/// Design notes:
/// </para>
/// <list type="bullet">
/// <item><description>
/// <see cref="PreviewAsync"/> returns a generic
/// <c>"This code can't be used on this cart."</c> on every failure path.
/// Even if the code doesn't exist, we don't say "code not found" — the
/// frontend must look identical for "typo" and "exhausted" so codes can't
/// be enumerated by a script.
/// </description></item>
/// <item><description>
/// <see cref="RedeemAsync"/> mirrors
/// <see cref="VoucherService.RedeemAsync"/>: filter-guarded <c>$inc</c>
/// for the counter, then write the audit row, then back-link the invoice.
/// The same race-condition posture applies (no surrounding transaction,
/// atomic per-step). Documented as a follow-up.
/// </description></item>
/// </list>
/// </summary>
internal class PromotionService : IPromotionService
{
    private readonly IMongoCollection<Promotion> _promotions;
    private readonly IMongoCollection<PromoRedemption> _redemptions;
    private readonly IInvoiceRedemptions _invoices;

    private const string GenericInvalid = "This code can't be used on this cart.";

    public PromotionService(IMongoDatabase context, IInvoiceRedemptions invoices)
    {
        _promotions  = context.GetCollection<Promotion>("Promotions");
        _redemptions = context.GetCollection<PromoRedemption>("PromoRedemptions");
        _invoices = invoices;
    }

    private static string NormaliseCode(string code) =>
        (code ?? string.Empty).Trim().ToUpperInvariant();

    /// <summary>
    /// Canonical aliases for product type strings. Handles the legacy
    /// "MERCH" → "MERCHANDISE" mismatch introduced before the checkbox
    /// values were aligned with <see cref="ProductService"/>'s whitelist.
    /// </summary>
    private static readonly Dictionary<string, string> TypeAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MERCH"] = "MERCHANDISE",
    };

    private static string NormaliseProductType(string type) =>
        TypeAliases.TryGetValue(type ?? "", out var canonical) ? canonical : (type ?? "").Trim().ToUpperInvariant();

    private static List<string> NormaliseProductTypes(List<string>? types) =>
        (types ?? new List<string>()).Select(NormaliseProductType).Where(t => t.Length > 0).Distinct().ToList();

    // ── Admin CRUD ─────────────────────────────────────────────────────

    public async Task<Promotion> CreateAsync(Promotion promotion)
    {
        if (promotion is null) throw new ArgumentNullException(nameof(promotion));
        promotion.Code = NormaliseCode(promotion.Code);
        if (string.IsNullOrWhiteSpace(promotion.Code))
            throw new ArgumentException("Code is required.", nameof(promotion));

        // Uniqueness: cheap pre-check. The DB ought to have a unique
        // index in production; this is a defence-in-depth check for the
        // admin UX so they get a friendly 400 instead of a Mongo dup-key
        // error.
        var clash = await _promotions.Find(p => p.Code == promotion.Code).AnyAsync();
        if (clash) throw new InvalidOperationException($"A promotion with code '{promotion.Code}' already exists.");

        promotion.CreatedAt = DateTime.UtcNow;
        promotion.UpdatedAt = DateTime.UtcNow;
        promotion.RedeemedCount = 0; // never trust client input on this counter
        promotion.EligibleProductTypes = NormaliseProductTypes(promotion.EligibleProductTypes);
        await _promotions.InsertOneAsync(promotion);
        return promotion;
    }

    public async Task<IEnumerable<Promotion>> ListAsync(bool? isActive = null)
    {
        var filter = isActive is null
            ? Builders<Promotion>.Filter.Empty
            : Builders<Promotion>.Filter.Eq(p => p.IsActive, isActive.Value);
        return await _promotions
            .Find(filter)
            .SortByDescending(p => p.CreatedAt)
            .ToListAsync();
    }

    public async Task<Promotion?> GetAsync(string id) =>
        await _promotions.Find(p => p.Id == id).FirstOrDefaultAsync();

    public async Task<bool> UpdateAsync(string id, Promotion update)
    {
        if (update is null) throw new ArgumentNullException(nameof(update));

        // Whitelisted fields only. RedeemedCount is intentionally excluded.
        var u = Builders<Promotion>.Update
            .Set(p => p.Code, NormaliseCode(update.Code))
            .Set(p => p.Type, update.Type)
            .Set(p => p.Value, update.Value)
            .Set(p => p.Description, update.Description)
            .Set(p => p.ValidFrom, update.ValidFrom)
            .Set(p => p.ValidUntil, update.ValidUntil)
            .Set(p => p.MaxRedemptions, update.MaxRedemptions)
            .Set(p => p.MaxRedemptionsPerClient, update.MaxRedemptionsPerClient)
            .Set(p => p.MinSubtotalVnd, update.MinSubtotalVnd)
            .Set(p => p.EligibleProductTypes, NormaliseProductTypes(update.EligibleProductTypes))
            .Set(p => p.IsActive, update.IsActive)
            .Set(p => p.UpdatedAt, DateTime.UtcNow);

        var res = await _promotions.UpdateOneAsync(p => p.Id == id, u);
        return res.ModifiedCount > 0;
    }

    public async Task<bool> DeactivateAsync(string id)
    {
        var u = Builders<Promotion>.Update
            .Set(p => p.IsActive, false)
            .Set(p => p.UpdatedAt, DateTime.UtcNow);
        var res = await _promotions.UpdateOneAsync(p => p.Id == id, u);
        return res.ModifiedCount > 0;
    }

    // ── Preview ────────────────────────────────────────────────────────

    public async Task<PromoPreviewResult> PreviewAsync(
        string code,
        decimal subtotalVnd,
        IEnumerable<string> productTypesInCart,
        string? clientId)
    {
        var result = await EvaluatePreviewAsync(code, subtotalVnd, productTypesInCart, clientId);
        return result.IsValid ? result : new PromoPreviewResult(false, GenericInvalid, null, 0, null);
    }

    // Keep diagnostic reasons inside the module. Preview is available to anonymous callers.
    private async Task<PromoPreviewResult> EvaluatePreviewAsync(
        string code, decimal subtotalVnd, IEnumerable<string> productTypesInCart, string? clientId)
    {
        var normalised = NormaliseCode(code);
        if (string.IsNullOrEmpty(normalised))
            return new PromoPreviewResult(false, "Please enter a promo code.", null, 0, null);

        var promo = await _promotions.Find(p => p.Code == normalised).FirstOrDefaultAsync();

        if (promo is null)
            return new PromoPreviewResult(false, $"Code \"{normalised}\" does not exist.", null, 0, null);

        if (!promo.IsActive)
            return new PromoPreviewResult(false, $"Code \"{normalised}\" is no longer active.", null, 0, null);

        var now = DateTime.UtcNow;
        if (promo.ValidFrom is { } from && now < from)
            return new PromoPreviewResult(false, $"This promo is not valid yet — starts {from:yyyy-MM-dd}.", null, 0, null);
        if (promo.ValidUntil is { } until && now >= until)
            return new PromoPreviewResult(false, $"This promo expired on {until:yyyy-MM-dd}.", null, 0, null);

        if (promo.MaxRedemptions is { } cap && promo.RedeemedCount >= cap)
            return new PromoPreviewResult(false, $"This promo has reached its maximum of {cap} redemptions.", null, 0, null);

        if (promo.MinSubtotalVnd is { } min && min > 0 && subtotalVnd < min)
            return new PromoPreviewResult(false, $"Cart subtotal ({subtotalVnd:N0} ₫) is below the minimum of {min:N0} ₫ required for this code.", null, 0, null);

        var cartTypes = (productTypesInCart ?? Enumerable.Empty<string>())
            .Where(t => !string.IsNullOrEmpty(t))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (promo.EligibleProductTypes is { Count: > 0 } eligible)
        {
            // Normalise stored values so legacy "MERCH" matches cart "MERCHANDISE"
            var normEligible = eligible.Select(NormaliseProductType).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var intersects = normEligible.Any(et => cartTypes.Contains(et));
            if (!intersects)
            {
                var allowed = string.Join(", ", normEligible);
                var inCart = cartTypes.Count > 0 ? string.Join(", ", cartTypes) : "(empty)";
                return new PromoPreviewResult(false,
                    $"This promo applies to [{allowed}] but the cart only contains [{inCart}].",
                    null, 0, null);
            }
        }

        // Per-client cap. Requires a logged-in client; anonymous carts
        // simply skip this check (the admin can still hammer-cap with
        // MaxRedemptions globally).
        if (!string.IsNullOrEmpty(clientId) && promo.MaxRedemptionsPerClient is { } perClient)
        {
            var used = await _redemptions.CountDocumentsAsync(r =>
                r.PromotionId == promo.Id && r.ClientId == clientId);
            if (used >= perClient)
                return new PromoPreviewResult(false, $"This client has already used this code {used} time(s) (limit: {perClient}).", null, 0, null);
        }

        // ── Compute discount ────────────────────────────────────────
        decimal discount = promo.Type switch
        {
            "PERCENT_OFF" => Math.Floor(subtotalVnd * Math.Clamp(promo.Value, 0, 100) / 100m),
            "FIXED_OFF"   => Math.Min(Math.Max(promo.Value, 0), subtotalVnd),
            _             => 0
        };

        if (discount <= 0)
            return new PromoPreviewResult(false, "Computed discount is 0 — check the promo value and cart subtotal.", null, 0, null);

        var label = promo.Type == "PERCENT_OFF"
            ? $"{promo.Value:0.##}% off"
            : $"−{discount:N0} ₫";

        return new PromoPreviewResult(true, null, promo.Id, discount, label);
    }

    // ── Redeem ─────────────────────────────────────────────────────────

    public async Task<PromoRedemption> RedeemAsync(
        string promotionId,
        string invoiceId,
        string clientId,
        decimal discountApplied,
        string codeSnapshot)
    {
        if (string.IsNullOrEmpty(promotionId))
            throw new ArgumentException("promotionId required.", nameof(promotionId));
        if (string.IsNullOrEmpty(invoiceId))
            throw new ArgumentException("invoiceId required.", nameof(invoiceId));
        if (discountApplied < 0)
            throw new ArgumentException("discountApplied must be non-negative.", nameof(discountApplied));

        var promo = await _promotions.Find(p => p.Id == promotionId).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException($"Promotion {promotionId} not found.");

        if (!promo.IsActive)
            throw new InvalidOperationException("This promotion is no longer active.");

        // Atomic $inc, guarded by MaxRedemptions (when set).
        var incFilter = Builders<Promotion>.Filter.And(
            Builders<Promotion>.Filter.Eq(p => p.Id, promotionId),
            Builders<Promotion>.Filter.Eq(p => p.IsActive, true),
            promo.MaxRedemptions is null
                ? Builders<Promotion>.Filter.Empty
                : Builders<Promotion>.Filter.Where(p =>
                    p.MaxRedemptions == null || p.RedeemedCount < p.MaxRedemptions.Value));

        var incUpdate = Builders<Promotion>.Update
            .Inc(p => p.RedeemedCount, 1)
            .Set(p => p.UpdatedAt, DateTime.UtcNow);

        var incResult = await _promotions.UpdateOneAsync(incFilter, incUpdate);
        if (incResult.ModifiedCount == 0)
            throw new InvalidOperationException("Promotion was just exhausted by a concurrent sale.");

        var redemption = new PromoRedemption
        {
            PromotionId     = promotionId,
            InvoiceId       = invoiceId,
            ClientId        = clientId,
            CodeSnapshot    = codeSnapshot ?? promo.Code,
            RedeemedAt      = DateTime.UtcNow,
            DiscountApplied = discountApplied,
        };
        await _redemptions.InsertOneAsync(redemption);

        // Best-effort back-link to the invoice. Failure here doesn't roll
        // back the counter — the redemption row already carries the link.
        await _invoices.LinkPromoAsync(invoiceId, redemption.Id);

        return redemption;
    }
}
