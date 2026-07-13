using FluentAssertions;
using SoulPilates.Core.Entities;
using SoulPilates.Services;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P2-S09 — locks in the private-class commission tier ladder using "Nhi" as
/// the canonical example from the slice spec:
///   • 0–70 classes → 20%
///   • 71–120       → 25%
///   • 121–150      → 30%
///   • 151+         → 35%
/// </summary>
public class PayrollTierResolutionTests
{
    private static Staff BuildNhi() => new Staff
    {
        Name = "Nhi",
        HasTieredPrivateCommission = true,
        FlatPrivateCommissionPct = 0.20m, // also the "below the lowest tier" fallback
        Tiers = new()
        {
            new CommissionTier { MinClasses = 0,   MaxClasses = 70,   CommissionPercentage = 0.20m },
            new CommissionTier { MinClasses = 71,  MaxClasses = 120,  CommissionPercentage = 0.25m },
            new CommissionTier { MinClasses = 121, MaxClasses = 150,  CommissionPercentage = 0.30m },
            new CommissionTier { MinClasses = 151, MaxClasses = null, CommissionPercentage = 0.35m },
        },
    };

    [Theory]
    [InlineData(0,   0.20)]
    [InlineData(1,   0.20)]
    [InlineData(70,  0.20)]   // top of bottom rung
    [InlineData(71,  0.25)]   // first of the next rung — exact spec assertion
    [InlineData(100, 0.25)]
    [InlineData(120, 0.25)]   // top of mid rung
    [InlineData(121, 0.30)]   // spec assertion
    [InlineData(150, 0.30)]   // top of upper rung
    [InlineData(151, 0.35)]   // spec assertion
    [InlineData(500, 0.35)]   // unbounded top rung
    public void Tier_resolution_matches_sheet(int privateClasses, double expectedPct)
    {
        var rate = PayrollService.ResolvePrivateCommissionRate(BuildNhi(), privateClasses);
        rate.Should().Be((decimal)expectedPct);
    }

    [Fact]
    public void Empty_tiers_falls_back_to_flat_rate()
    {
        var staff = new Staff
        {
            HasTieredPrivateCommission = true,
            FlatPrivateCommissionPct = 0.42m,
            Tiers = new(),
        };
        PayrollService.ResolvePrivateCommissionRate(staff, 100).Should().Be(0.42m);
    }

    [Fact]
    public void HasTieredPrivateCommission_false_uses_flat_rate_unconditionally()
    {
        var staff = BuildNhi();
        staff.HasTieredPrivateCommission = false;
        // Even at 200 classes (which would be 35% under tiers), the flat 20% wins.
        PayrollService.ResolvePrivateCommissionRate(staff, 200).Should().Be(0.20m);
    }
}
