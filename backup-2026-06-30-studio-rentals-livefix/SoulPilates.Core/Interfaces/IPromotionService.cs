using System.Collections.Generic;
using System.Threading.Tasks;
using SoulPilates.Core.Entities;

namespace SoulPilates.Core.Interfaces;

/// <summary>
/// Result of <see cref="IPromotionService.PreviewAsync"/>.
///
/// <para>
/// Two important UX invariants:
/// </para>
/// <list type="bullet">
/// <item><description>
/// On failure, <see cref="Reason"/> is a single-sentence, customer-friendly
/// string. It MUST NOT leak whether the code "exists" — every "not valid"
/// case (typo, expired, exhausted, wrong product type, inactive) collapses
/// to a generic "This code can't be used on this cart." UI string. The
/// server may include a more specific reason for the admin console, but
/// the customer surface always uses the generic phrasing.
/// </description></item>
/// <item><description>
/// On success, <see cref="DiscountVnd"/> is the exact VND amount the
/// caller should deduct from the cart subtotal (rounded down to whole
/// dong; we never produce fractional VND).
/// </description></item>
/// </list>
/// </summary>
public record PromoPreviewResult(
    bool IsValid,
    string? Reason,
    string? PromotionId,
    decimal DiscountVnd,
    string? Label);

/// <summary>
/// Customer-entered promo-code lifecycle (SOW §11.3, Phase-3 slice P3-S12).
///
/// <para>
/// Distinct from <see cref="IVoucherService"/>:
///   - <b>Promotions</b> are codes a customer/receptionist types.
///   - <b>Vouchers</b> are pre-printed batches handed to B2B partners.
/// See <see cref="Promotion"/> for the full rationale.
/// </para>
/// </summary>
public interface IPromotionService
{
    // ── Admin CRUD ─────────────────────────────────────────────────────

    /// <summary>Insert a new promo. Code is normalised (upper-cased + trimmed).</summary>
    Task<Promotion> CreateAsync(Promotion promotion);

    /// <summary>List all promotions. <paramref name="isActive"/> filters when non-null.</summary>
    Task<IEnumerable<Promotion>> ListAsync(bool? isActive = null);

    Task<Promotion?> GetAsync(string id);

    /// <summary>
    /// Whitelist-based update — <see cref="Promotion.RedeemedCount"/> is
    /// NOT mutable so a stale client copy can't roll back a redemption
    /// posted concurrently from POS.
    /// </summary>
    Task<bool> UpdateAsync(string id, Promotion update);

    /// <summary>
    /// Soft-delete: flips <see cref="Promotion.IsActive"/> to false.
    /// History is preserved.
    /// </summary>
    Task<bool> DeactivateAsync(string id);

    // ── Validation + redemption ───────────────────────────────────────

    /// <summary>
    /// Lookup + validate a code against the current cart context.
    /// Anonymous-safe (no auth) — callable from the customer portal.
    /// Returns a redacted <see cref="PromoPreviewResult"/> that does not
    /// leak any catalog information.
    /// </summary>
    /// <param name="code">Raw code as entered by the user. Will be trimmed + upper-cased.</param>
    /// <param name="subtotalVnd">Pre-discount cart total in VND.</param>
    /// <param name="productTypesInCart">
    /// Distinct list of <c>Product.Type</c> values in the cart. Used to
    /// honour <see cref="Promotion.EligibleProductTypes"/>.
    /// </param>
    /// <param name="clientId">
    /// Optional. When provided, lets the validator honour
    /// <see cref="Promotion.MaxRedemptionsPerClient"/>.
    /// </param>
    Task<PromoPreviewResult> PreviewAsync(
        string code,
        decimal subtotalVnd,
        IEnumerable<string> productTypesInCart,
        string? clientId);

    /// <summary>
    /// Atomically redeem a promotion against an invoice:
    /// writes a <see cref="PromoRedemption"/>, increments
    /// <see cref="Promotion.RedeemedCount"/> via <c>$inc</c> guarded by
    /// <c>RedeemedCount &lt; MaxRedemptions</c>, and back-links the
    /// invoice's <see cref="Invoice.PromoRedemptionId"/>.
    /// Throws on a lost race ("Promotion was just exhausted by a concurrent sale").
    /// </summary>
    Task<PromoRedemption> RedeemAsync(
        string promotionId,
        string invoiceId,
        string clientId,
        decimal discountApplied,
        string codeSnapshot);
}
