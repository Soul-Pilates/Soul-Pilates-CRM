namespace SoulPilates.Modules.Payroll.Contracts;

/// <summary>
/// P3-S10 — current-month earnings projection for the instructor portal.
/// Mirrors <see cref="SoulPilates.Modules.Payroll.Contracts.InstructorPayrollResult"/>
/// but adds a tier-progress sub-object that the admin payroll path
/// doesn't need.
/// </summary>
public class InstructorEarningsDto
{
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }

    public decimal BaseSalaryAmount { get; set; }
    public decimal GroupClassEarnings { get; set; }
    public decimal PrivateClassEarnings { get; set; }
    public decimal TotalPay { get; set; }

    public int TotalGroupClasses { get; set; }
    public int TotalPrivateClasses { get; set; }

    /// <summary>
    /// The high-motivation tier-meter sub-object. Null when the instructor
    /// is on a flat commission (no tier ladder) so the frontend can hide
    /// the meter entirely.
    /// </summary>
    public TierProgressDto? TierProgress { get; set; }

    /// <summary>
    /// SPM-90 — headcount-payout breakdown sub-object. Non-null only for
    /// instructors on the <c>FIXED_HEADCOUNT</c> commission model; null for
    /// every other model so the frontend can hide the headcount block. The
    /// fixed-headcount path leaves <see cref="TierProgress"/> null (that meter
    /// is private-class-tier specific), so this is the headcount instructor's
    /// equivalent breakdown.
    /// </summary>
    public HeadcountBreakdownDto? HeadcountBreakdown { get; set; }
}

/// <summary>
/// SPM-90 — describes how a <c>FIXED_HEADCOUNT</c> instructor's group-class
/// earnings were built up this period. Each booked SEAT counts as a student
/// (multi-seat group bookings respect <c>Attendance.Quantity</c>); empty-arrival
/// attendees (<c>CountsTowardsCommission == false</c>) are excluded from the
/// count. Used by the earnings-page headcount breakdown block.
/// </summary>
public class HeadcountBreakdownDto
{
    /// <summary>
    /// Total students counted this period — the SUM of <c>Attendance.Quantity</c>
    /// across all counting attendances of completed group classes. This is the
    /// figure fed into the headcount payout ladder.
    /// </summary>
    public int TotalStudentsCounted { get; set; }

    /// <summary>
    /// Number of completed group classes that contributed at least one counted
    /// student this period.
    /// </summary>
    public int TotalGroupClasses { get; set; }

    /// <summary>
    /// The resolved headcount payout for the period — the group-class earnings
    /// produced by walking the students through the ladder. Equals the
    /// instructor's <c>GroupClassEarnings</c> for the fixed-headcount model.
    /// </summary>
    public decimal HeadcountPayout { get; set; }

    /// <summary>
    /// Effective average pay per counted student
    /// (<see cref="HeadcountPayout"/> ÷ <see cref="TotalStudentsCounted"/>), or
    /// zero when no students were counted. Useful as a per-head summary on the
    /// page since the ladder itself can be marginal/flat/flat-rate.
    /// </summary>
    public decimal AveragePerStudent { get; set; }

    /// <summary>
    /// True when the instructor has an explicit headcount-tier ladder
    /// configured; false when the flat <c>RatePerHead</c> fallback was used.
    /// Lets the page label the per-head figure as a ladder average vs a flat
    /// rate.
    /// </summary>
    public bool HasLadder { get; set; }

    /// <summary>
    /// True when the ladder is interpreted in marginal (income-tax-bracket)
    /// mode; false for flat whole-class mode. Only meaningful when
    /// <see cref="HasLadder"/> is true.
    /// </summary>
    public bool UseMarginalTiers { get; set; }
}

/// <summary>
/// P3-S10 — describes where the instructor stands on the commission
/// ladder and how many private classes they need to bump to the next
/// rung. Used by the earnings page progress meter.
/// </summary>
public class TierProgressDto
{
    /// <summary>Rate currently being applied to private class earnings.</summary>
    public decimal CurrentRate { get; set; }

    /// <summary>Private classes the instructor has taught this period.</summary>
    public int ClassesAtCurrentTier { get; set; }

    /// <summary>
    /// Number of additional private classes needed to reach the next
    /// rung's lower bound. Null when the instructor is already on the
    /// top rung — the frontend hides the "X more to next tier" hint
    /// in that case.
    /// </summary>
    public int? ClassesToNextTier { get; set; }

    /// <summary>Commission rate the next rung would unlock. Null if at top.</summary>
    public decimal? NextTierRate { get; set; }
}
