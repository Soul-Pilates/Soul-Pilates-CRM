using FluentAssertions;
using SoulPilates.Core.Entities;
using SoulPilates.Services;

namespace SoulPilates.Tests.Services;

/// <summary>
/// Locks the math for <see cref="PayrollService.ResolveHeadcountPayout"/>.
/// Covers the legacy single-rate fallback, the marginal-bracket walker, and
/// the flat whole-class lookup.
/// </summary>
public class HeadcountPayoutTests
{
    private static Staff BuildLegacy(decimal rate) => new Staff
    {
        Name = "Legacy",
        CommissionModel = "FIXED_HEADCOUNT",
        RatePerHead = rate,
        HeadcountTiers = new(),
    };

    private static Staff BuildTiered(bool marginal) => new Staff
    {
        Name = "Tiered",
        CommissionModel = "FIXED_HEADCOUNT",
        UseMarginalHeadcountTiers = marginal,
        HeadcountTiers = new()
        {
            new HeadcountPayoutTier { MinStudents = 1, MaxStudents = 2,    RatePerStudent = 100_000m },
            new HeadcountPayoutTier { MinStudents = 3, MaxStudents = 7,    RatePerStudent = 300_000m },
            new HeadcountPayoutTier { MinStudents = 8, MaxStudents = null, RatePerStudent = 500_000m },
        },
    };

    private static Staff BuildPrivateSpecific() => new Staff
    {
        Name = "Private tiers",
        CommissionModel = "FIXED_HEADCOUNT",
        UseMarginalHeadcountTiers = false,
        RatePerHead = 120_000m,
        HeadcountTiers = new()
        {
            new HeadcountPayoutTier { MinStudents = 1, MaxStudents = null, RatePerStudent = 120_000m },
        },
        PrivateRatePerHead = 220_000m,
        PrivateHeadcountTiers = new()
        {
            new HeadcountPayoutTier { MinStudents = 1, MaxStudents = null, RatePerStudent = 220_000m },
        },
    };

    // ── Legacy fallback ────────────────────────────────────────────────

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 50_000)]
    [InlineData(5, 250_000)]
    public void Empty_tiers_falls_back_to_legacy_RatePerHead(int students, int expected)
    {
        var staff = BuildLegacy(50_000m);
        PayrollService.ResolveHeadcountPayout(staff, students).Should().Be(expected);
    }

    // ── Marginal (income-tax-bracket) math ─────────────────────────────

    [Theory]
    [InlineData(0,  0)]                                           // nobody attended
    [InlineData(1,  100_000)]                                     // 1×100k
    [InlineData(2,  200_000)]                                     // 2×100k
    [InlineData(3,  500_000)]                                     // 2×100k + 1×300k
    [InlineData(5,  1_100_000)]                                   // 2×100k + 3×300k — the user's example
    [InlineData(7,  1_700_000)]                                   // 2×100k + 5×300k
    [InlineData(8,  2_200_000)]                                   // 2×100k + 5×300k + 1×500k
    [InlineData(10, 3_200_000)]                                   // walks into the unbounded top rung
    public void Marginal_tiers_apply_per_student_bracket_rate(int students, int expected)
    {
        var staff = BuildTiered(marginal: true);
        PayrollService.ResolveHeadcountPayout(staff, students).Should().Be(expected);
    }

    // ── Flat (whole-class) math ────────────────────────────────────────

    [Theory]
    [InlineData(0,  0)]
    [InlineData(2,  200_000)]    // 2 students at 100k each
    [InlineData(5,  1_500_000)]  // whole class lands in 300k rung → 5×300k
    [InlineData(8,  4_000_000)]  // top rung → 8×500k
    [InlineData(12, 6_000_000)]  // unbounded top rung still applies → 12×500k
    public void Flat_tiers_charge_whole_class_at_single_rate(int students, int expected)
    {
        var staff = BuildTiered(marginal: false);
        PayrollService.ResolveHeadcountPayout(staff, students).Should().Be(expected);
    }

    // ── Defensive edge cases ───────────────────────────────────────────

    [Fact]
    public void Negative_students_returns_zero()
    {
        PayrollService.ResolveHeadcountPayout(BuildTiered(marginal: true), -1).Should().Be(0m);
    }

    [Fact]
    public void Tiers_saved_out_of_order_still_resolve_correctly()
    {
        // Admin UI may persist rungs in insertion order rather than sorted —
        // the resolver normalises internally.
        var staff = new Staff
        {
            CommissionModel = "FIXED_HEADCOUNT",
            UseMarginalHeadcountTiers = true,
            HeadcountTiers = new()
            {
                new HeadcountPayoutTier { MinStudents = 8, MaxStudents = null, RatePerStudent = 500_000m },
                new HeadcountPayoutTier { MinStudents = 1, MaxStudents = 2,    RatePerStudent = 100_000m },
                new HeadcountPayoutTier { MinStudents = 3, MaxStudents = 7,    RatePerStudent = 300_000m },
            },
        };
        PayrollService.ResolveHeadcountPayout(staff, 5).Should().Be(1_100_000m);
    }

    [Fact]
    public void Private_classes_use_private_specific_fixed_headcount_rates()
    {
        var staff = BuildPrivateSpecific();

        PayrollService.ResolveHeadcountPayout(staff, 1, isPrivate: false).Should().Be(120_000m);
        PayrollService.ResolveHeadcountPayout(staff, 1, isPrivate: true).Should().Be(220_000m);
    }

    [Fact]
    public void Private_classes_fall_back_to_group_ladder_when_no_private_specific_rate_exists()
    {
        var staff = BuildTiered(marginal: false);

        PayrollService.ResolveHeadcountPayout(staff, 5, isPrivate: true).Should().Be(1_500_000m);
    }
}
