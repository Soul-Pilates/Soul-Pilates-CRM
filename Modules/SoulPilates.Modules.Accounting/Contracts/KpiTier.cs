namespace SoulPilates.Modules.Accounting.Contracts;

/// <summary>
/// One rung of a goal-based KPI ladder (e.g. "10 clients -> 100,000 VND").
/// Shared shape for the reception headcount ladder, Google-review tiers,
/// marketing video tiers, and the instructor class-count bonus ladder —
/// all of these are "hit this number, unlock this flat VND amount."
/// </summary>
public class KpiTier
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = string.Empty;
    public int Goal { get; set; }
    public decimal RewardAmount { get; set; }
}
