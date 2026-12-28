using SoulPilates.SharedKernel;
using System;
using System.Collections.Generic;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Marketing.Contracts;

/// <summary>
/// A customer-entered promo code (e.g. <c>WELCOME10</c>) that deducts a
/// percentage or fixed VND amount from an invoice.
///
/// SOW §11.3 / Phase-3 slice P3-S12.
///
/// <para>
/// Distinct from <see cref="VoucherBatch"/>:
///   - <b>Promotion</b> = a single shareable code, redeemable up to N times
///     (the marketing / customer-acquisition tool).
///   - <b>VoucherBatch</b> = a printed-and-handed drop of N physical
///     vouchers, redeemed one-by-one (the B2B partner-payable tool).
/// Both layers stack on the same invoice; total discount is clamped at
/// the line subtotal in <see cref="IInvoiceService"/>.
/// </para>
///
/// <para>
/// The denormalised <see cref="RedeemedCount"/> is the source of truth for
/// the "remaining" calculation and is incremented atomically via $inc by
/// <see cref="SoulPilates.Modules.Marketing.Contracts.IPromotionService.RedeemAsync"/>.
/// </para>
/// </summary>
public class Promotion : BaseEntity
{
    /// <summary>
    /// Display code, e.g. <c>WELCOME10</c>. Stored upper-cased and trimmed
    /// (see <c>PromotionService.NormaliseCode</c>). Unique across all
    /// promotions; the controller rejects duplicates on create.
    /// </summary>
    public string Code { get; set; } = null!;

    /// <summary>
    /// <c>"PERCENT_OFF"</c> | <c>"FIXED_OFF"</c>.
    /// <c>FREE_ITEM</c> is intentionally NOT supported in v1
    /// (Q3-S12-1, deferred to a follow-up).
    /// </summary>
    public string Type { get; set; } = "PERCENT_OFF";

    /// <summary>
    /// Discount value, interpreted by <see cref="Type"/>:
    ///   - <c>PERCENT_OFF</c>: 0–100 (percent).
    ///   - <c>FIXED_OFF</c>: VND amount.
    /// </summary>
    public decimal Value { get; set; }

    /// <summary>Optional human-readable description, shown in admin UI.</summary>
    public string? Description { get; set; }

    public DateTime? ValidFrom { get; set; }
    public DateTime? ValidUntil { get; set; }

    /// <summary>Null = unlimited. Hard cap across all clients.</summary>
    public int? MaxRedemptions { get; set; }

    /// <summary>
    /// Denormalised counter incremented by
    /// <see cref="SoulPilates.Modules.Marketing.Contracts.IPromotionService.RedeemAsync"/>.
    /// Always defaulted to 0 on create regardless of client input.
    /// </summary>
    public int RedeemedCount { get; set; }

    /// <summary>
    /// Null = unlimited per client. e.g. <c>1</c> = single-use voucher per
    /// account, the most common "welcome bonus" shape.
    /// </summary>
    public int? MaxRedemptionsPerClient { get; set; }

    /// <summary>
    /// Null or 0 = no minimum. Promo is rejected at preview-time if the
    /// cart subtotal is below this threshold.
    /// </summary>
    public decimal? MinSubtotalVnd { get; set; }

    /// <summary>
    /// Empty = all product types eligible. Otherwise the cart must
    /// contain at least one line of an eligible type for the promo to
    /// apply (e.g. <c>["GROUP_PACKAGE", "PRIVATE_PACKAGE"]</c> to target
    /// package campaigns and exclude merch).
    /// </summary>
    public List<string> EligibleProductTypes { get; set; } = new();

    /// <summary>
    /// Soft-deletion flag. Inactive codes are hidden from the active list
    /// and rejected at preview time with a generic reason (the user-facing
    /// frontend MUST NOT leak whether the code "exists but is inactive"
    /// versus "never existed" — Q3-S12-2 default A).
    /// </summary>
    public bool IsActive { get; set; } = true;
}
