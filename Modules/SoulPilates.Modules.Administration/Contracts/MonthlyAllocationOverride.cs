using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Administration.Contracts;

/// <summary>
/// Per-month override of the studio's washout allocation percentages.
/// When present for a given Year/Month, the accounting engine prefers these
/// values over <see cref="GlobalSettings.MarketingSplitPercentage"/> /
/// <see cref="GlobalSettings.SavingsSplitPercentage"/> /
/// <see cref="GlobalSettings.OwnersSplitPercentage"/>.
///
/// Mirrors the studio's historical sheet, which bumped Feb-Mar 2026 to 8/22/70
/// to absorb a one-off marketing push. The override row carries the rationale
/// in <see cref="Note"/> so future-them remembers why.
/// </summary>
public class MonthlyAllocationOverride : BaseEntity
{
    public int Year { get; set; }

    /// <summary>1–12; validated at write time.</summary>
    public int Month { get; set; }

    public decimal MarketingPercentage { get; set; }
    public decimal SavingsPercentage { get; set; }
    public decimal OwnersPercentage { get; set; }

    /// <summary>Free-text rationale for the override (e.g. "Q1 marketing push").</summary>
    public string Note { get; set; } = string.Empty;
}
