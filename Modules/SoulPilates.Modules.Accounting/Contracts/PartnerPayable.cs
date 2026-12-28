using SoulPilates.SharedKernel;
namespace SoulPilates.Modules.Accounting.Contracts;

/// <summary>
/// Per-partner per-month aggregate of <see cref="RefereePayout"/> rows. The
/// partner-side analogue of <see cref="StaffPayable"/>: surfaces in the
/// Washout view's "Partner payouts" section and inherits the same idempotent-
/// recompute / paid-status-preserved contract.
///
/// <para>
/// <c>TotalPayable</c> equals <c>CommissionAmount</c> today — the field is
/// kept structurally separate so future credits (refunds, manual adjustments)
/// can compose into the same row without breaking historical sums.
/// </para>
/// </summary>
public class PartnerPayable : BaseEntity
{
    public string PartnerId { get; set; } = null!;

    /// <summary>Denormalised for display; refreshed on every recompute.</summary>
    public string PartnerBusinessName { get; set; } = null!;

    public int Year { get; set; }
    public int Month { get; set; }

    public decimal CommissionAmount { get; set; }
    public decimal TotalPayable { get; set; }

    public string PaidStatus { get; set; } = "PENDING"; // "PENDING" | "PAID"
    public DateTime? PaidAt { get; set; }
}
