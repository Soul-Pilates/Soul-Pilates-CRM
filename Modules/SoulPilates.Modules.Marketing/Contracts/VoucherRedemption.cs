using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System;

namespace SoulPilates.Modules.Marketing.Contracts;

/// <summary>
/// One physical voucher being redeemed against one invoice.
/// SOW \u00a711.2 (track redemptions per batch).
///
/// Per slice P1-S12:
///   - Created by <see cref="SoulPilates.Modules.Marketing.Contracts.IVoucherService.RedeemAsync"/>
///     when the receptionist applies a voucher at POS.
///   - Coupled with an atomic <c>$inc</c> of the parent batch's
///     <c>RedeemedCount</c> so the batch's "remaining" view stays correct.
///   - <see cref="DiscountApplied"/> is the VND that was actually deducted
///     from this invoice (after percent-of-subtotal / fixed / B1G1 math).
/// </summary>
public class VoucherRedemption : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string BatchId { get; set; } = null!;

    [BsonRepresentation(BsonType.ObjectId)]
    public string InvoiceId { get; set; } = null!;

    [BsonRepresentation(BsonType.ObjectId)]
    public string ClientId { get; set; } = null!;

    public DateTime RedeemedAt { get; set; } = DateTime.UtcNow;

    /// <summary>VND actually deducted from the invoice for this voucher.</summary>
    public decimal DiscountApplied { get; set; }
}
