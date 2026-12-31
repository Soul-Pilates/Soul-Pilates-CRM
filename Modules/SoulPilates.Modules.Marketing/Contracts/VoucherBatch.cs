using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System;

namespace SoulPilates.Modules.Marketing.Contracts;

/// <summary>
/// A single drop of vouchers handed to a partner business.
/// SOW A.11.2 (Voucher Batches).
///
/// Per slice P1-S11: granularity is <b>per-batch</b> (not per-partner) so that
/// a single partner can have multiple campaigns over time, each with its own
/// type / value / drop date / quantity, and its own redemption tally.
/// </summary>
public class VoucherBatch : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string PartnerId { get; set; } = null!;

    /// <summary>How many vouchers were printed/handed over.</summary>
    public int Quantity { get; set; }

    /// <summary>"B1G1", "PERCENT_OFF", "FIXED_OFF", "FREE_CLASS".</summary>
    public string VoucherType { get; set; } = "B1G1";

    /// <summary>
    /// Discount value. Interpreted by <see cref="VoucherType"/>:
    ///   - PERCENT_OFF: 0\u2013100 (percent)
    ///   - FIXED_OFF: VND amount
    ///   - B1G1 / FREE_CLASS: ignored (kept for future flexibility)
    /// </summary>
    public decimal Value { get; set; }

    /// <summary>Receptionist name who physically dropped off the batch (free-form).</summary>
    public string DroppedByStaffName { get; set; } = "";

    public DateTime DroppedAt { get; set; }

    public DateTime? ExpiresAt { get; set; }

    /// <summary>
    /// Denormalised redemption count, incremented by P1-S12 redemption flow.
    /// Defaulted to 0 here so this slice's CRUD operations don't need to touch it.
    /// </summary>
    public int RedeemedCount { get; set; }

    public string? Notes { get; set; }
}
