namespace SoulPilates.Modules.Staff.Contracts;

/// <summary>
/// One rung of a revenue-based commission ladder (P&amp;L "owner commission").
/// The tier whose <c>[MinRevenue, MaxRevenue]</c> range covers the studio's
/// TOTAL paid revenue for the month is selected, and its <see cref="Percentage"/>
/// is applied to that whole monthly revenue.
///
/// <para>
/// Example (Santino): <c>{Min:0, Max:100000000, Pct:0.04}</c> and
/// <c>{Min:100000000, Max:null, Pct:0.05}</c> — 4% when the month's revenue is
/// under 100M, 5% at or above.
/// </para>
/// </summary>
public class RevenueCommissionTier
{
    /// <summary>Inclusive lower bound on monthly revenue for this rung to apply.</summary>
    public decimal MinRevenue { get; set; }

    /// <summary>Exclusive upper bound; <c>null</c> means "no upper bound" (top rung).</summary>
    public decimal? MaxRevenue { get; set; }

    /// <summary>Commission rate (e.g. <c>0.05m</c> for 5%) applied to the whole month's revenue.</summary>
    public decimal Percentage { get; set; }
}
