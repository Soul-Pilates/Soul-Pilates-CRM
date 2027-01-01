namespace SoulPilates.Modules.Marketing.Contracts;

/// <summary>
/// One rung of a B2B partner's commission ladder. Identical shape to
/// <see cref="CommissionTier"/> (the staff version) but keyed on
/// <c>MinPackagesQty</c> — the number of qualifying-product units on a single
/// invoice line — rather than monthly class count.
///
/// <para>
/// Resolution rule (mirrors the staff ladder): for a line with quantity Q,
/// pick the tier with the highest <c>MinPackagesQty ≤ Q</c>. If no tier
/// matches (Q is below every rung), the partner earns 0% on that line.
/// </para>
///
/// <para>
/// Designed for the "bigger packs earn more" referral model:
/// <c>1+ → 5%, 10+ → 7%</c> means a 9-pack is 5%, a 10-pack is 7%.
/// </para>
/// </summary>
public class PartnerCommissionTier
{
    /// <summary>Inclusive lower bound on a single line's <c>Quantity</c>.</summary>
    public int MinPackagesQty { get; set; }

    /// <summary>Commission percentage (e.g. <c>0.05m</c> = 5%).</summary>
    public decimal CommissionPercentage { get; set; }
}
