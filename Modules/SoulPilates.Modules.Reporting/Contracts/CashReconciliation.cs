using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Reporting.Contracts;

/// <summary>
/// End-of-day cash count: what an admin physically counted in the till vs.
/// what the system computed as cash revenue for that business day (from real
/// Payment rows with Method == "CASH"), so a shortfall/surplus is caught the
/// same day instead of getting buried in a month-end washout. One row per
/// calendar day (upserted — re-submitting the same day replaces it).
/// </summary>
[BsonIgnoreExtraElements]
public class CashReconciliation : BaseEntity
{
    /// <summary>The business day being reconciled, midnight UTC.</summary>
    public DateTime Date { get; set; }

    /// <summary>
    /// Snapshot of the live system-computed cash total for <see cref="Date"/>
    /// at the moment this reconciliation was submitted (not recomputed later —
    /// a stable record of what the system said that day, for audit purposes).
    /// </summary>
    public decimal SystemCashAmountVnd { get; set; }

    /// <summary>What the admin physically counted in the till.</summary>
    public decimal CountedCashAmountVnd { get; set; }

    /// <summary>CountedCashAmountVnd - SystemCashAmountVnd. Negative = cash missing.</summary>
    public decimal VarianceVnd { get; set; }

    public string? Note { get; set; }

    [BsonRepresentation(BsonType.ObjectId)]
    public string? ReconciledByStaffId { get; set; }

    public string ReconciledByName { get; set; } = string.Empty;

    public DateTime ReconciledAt { get; set; } = DateTime.UtcNow;
}
