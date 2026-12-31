namespace SoulPilates.Modules.Administration.Contracts;

/// <summary>
/// Partial-update payload for the VIP-program settings (targeted $set, mirrors
/// <see cref="RetentionSettingsPatch"/> so the VIP card saves without re-supplying
/// unrelated settings).
/// </summary>
public class VipSettingsPatch
{
    public bool EnableVipProgram { get; set; } = true;
    public decimal VipMinimumSpend { get; set; } = 10_000_000m;
    public decimal SuperVipMinimumSpend { get; set; } = 20_000_000m;
    public int SuperVipMinimumClasses { get; set; } = 20;
}
