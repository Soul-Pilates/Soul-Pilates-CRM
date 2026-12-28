using SoulPilates.SharedKernel;
using System;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Marketing.Contracts;

/// <summary>
/// Audit row written when a <see cref="Promotion"/> is successfully
/// applied to an <see cref="Invoice"/>.
///
/// SOW §11.3 / Phase-3 slice P3-S12. Mirrors <see cref="VoucherRedemption"/>'s
/// shape exactly so future analytics joins can union the two collections
/// into a single "discount events" view.
///
/// <para>
/// Created exclusively by
/// <see cref="SoulPilates.Modules.Marketing.Contracts.IPromotionService.RedeemAsync"/>,
/// coupled with an atomic <c>$inc</c> of the parent
/// <see cref="Promotion.RedeemedCount"/>.
/// </para>
///
/// <para>
/// <see cref="CodeSnapshot"/> persists the literal code the customer
/// entered so historical receipts remain readable even after the parent
/// <see cref="Promotion"/> is renamed or deactivated.
/// </para>
/// </summary>
public class PromoRedemption : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string PromotionId { get; set; } = null!;

    [BsonRepresentation(BsonType.ObjectId)]
    public string InvoiceId { get; set; } = null!;

    [BsonRepresentation(BsonType.ObjectId)]
    public string ClientId { get; set; } = null!;

    /// <summary>
    /// The literal code as entered at the time of redemption. Snapshotted
    /// so admin-side renames of the parent <see cref="Promotion.Code"/>
    /// don't rewrite history on receipts and reports.
    /// </summary>
    public string CodeSnapshot { get; set; } = null!;

    public DateTime RedeemedAt { get; set; } = DateTime.UtcNow;

    /// <summary>VND actually deducted from the invoice for this code.</summary>
    public decimal DiscountApplied { get; set; }
}
