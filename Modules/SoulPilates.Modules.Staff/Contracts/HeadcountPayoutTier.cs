namespace SoulPilates.Modules.Staff.Contracts;

/// <summary>
/// One rung of a per-student fixed-pay ladder for instructors on the
/// <c>FIXED_HEADCOUNT</c> commission model. A group class with N attendees
/// pays the instructor by walking N through this ladder.
///
/// <para>
/// <b>Naming note.</b> A separate <see cref="HeadcountTier"/> already lives
/// on <see cref="Product"/> with very different semantics (rental and
/// freelance-product pricing). This type is exclusively for instructor
/// payroll and is therefore explicitly named <c>HeadcountPayoutTier</c> to
/// prevent confusion.
/// </para>
///
/// <para>
/// Two interpretations are supported, switched per-staff by
/// <see cref="Staff.UseMarginalHeadcountTiers"/>:
/// </para>
///
/// <para>
/// <b>Marginal (income-tax-bracket style — default).</b>
/// Each student is paid at the rate of the rung their position falls into:
/// for tiers of <c>[1-2] × 100k</c>, <c>[3-7] × 300k</c> a class with 5
/// students earns <c>2×100k + 3×300k = 1,100,000</c>.
/// </para>
///
/// <para>
/// <b>Flat (whole-class).</b>
/// The whole class is paid at a single rate — whichever rung contains the
/// total student count. Same class with 5 students earns <c>5×300k =
/// 1,500,000</c>.
/// </para>
///
/// <para>
/// <b>Range semantics.</b> Inclusive on both ends; <c>MaxStudents == null</c>
/// means the rung extends to infinity (typical for the top rung). The
/// expected admin UI orders rungs by <c>MinStudents</c> ascending without
/// gaps; the resolution algorithm is defensive about overlaps regardless.
/// </para>
/// </summary>
public class HeadcountPayoutTier
{
    /// <summary>Inclusive lower bound on student-count for this rung.</summary>
    public int MinStudents { get; set; }

    /// <summary>Inclusive upper bound; <c>null</c> means "no upper bound" (top rung).</summary>
    public int? MaxStudents { get; set; }

    /// <summary>VND paid per student that falls in this rung.</summary>
    public decimal RatePerStudent { get; set; }
}
