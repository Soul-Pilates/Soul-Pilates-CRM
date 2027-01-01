using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Accounting.Contracts;

/// <summary>
/// A free-text KPI the owner defines on the fly with its own dedicated amount,
/// manually marked as (partially) achieved. e.g. Label="Uniform compliance",
/// MaxAmount=100000, AchievedAmount=100000 once the owner checks it off.
/// </summary>
public class CustomKpiItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = string.Empty;
    public decimal MaxAmount { get; set; }
    public decimal AchievedAmount { get; set; }
}

/// <summary>
/// One line inside an instructor KPI category. Either goal-tiered (Tiers has
/// rows — admin picks the tier actually hit via AchievedAmount) or a plain
/// manually-checked item (Tiers empty — admin just types the achieved amount,
/// up to MaxAmount). Google-review lines are driven by what reception submits
/// (Core category's GoogleReviewCount on the matching month), so the admin
/// usually just confirms the computed tier rather than typing a number.
/// </summary>
public class InstructorKpiLine
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = string.Empty;
    public decimal MaxAmount { get; set; }
    public List<KpiTier> Tiers { get; set; } = new();
    public decimal AchievedAmount { get; set; }
}

/// <summary>
/// One of the instructor KPI's weighted buckets (Coach Development & Training,
/// Customer Service, Marketing, Contact/Customer Care). MaxAmount is this
/// category's slice of the config's MaxKpiAmount — editable/interchangeable,
/// the service flags (non-blocking) when the category maxes don't sum to
/// MaxKpiAmount so the admin can rebalance.
/// </summary>
public class InstructorKpiCategory
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public decimal MaxAmount { get; set; }
    public List<InstructorKpiLine> Lines { get; set; } = new();
}

/// <summary>
/// Per-staff-member, per-month KPI configuration. Replaces the old studio-wide
/// <see cref="ReceptionistKpiMonthOverride"/> for everything EXCEPT historical
/// months, which keep using the legacy entity/service untouched so December
/// 2026 payroll already in flight isn't disturbed. New reception configs only
/// start from 2027-01; instructor KPI is brand new so it can start immediately
/// (see StaffKpiService.EarliestSelectableMonth).
/// </summary>
// Fields get retired over time (e.g. HeadcountAchieved, once stored, now
// computed live) — ignore whatever's left over in old documents instead of
// throwing on deserialize.
[BsonIgnoreExtraElements]
public class StaffKpiConfig : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string StaffId { get; set; } = null!;

    public string StaffType { get; set; } = "RECEPTION"; // "RECEPTION", "INSTRUCTOR"

    public int Year { get; set; }
    public int Month { get; set; }

    /// <summary>False until the get-or-create seed (carry-forward from the previous month, or defaults) has run once.</summary>
    public bool ConfigInitialized { get; set; } = false;

    public string Note { get; set; } = string.Empty;

    // ── Reception ──────────────────────────────────────────────────
    // Achieved counts (headcount/package sales/Google reviews) are never
    // stored — they're computed live from real data every read (see
    // StaffKpiService.ComputeAchievedAsync) so they can never go stale or be
    // typed in wrong. Only the tier ladders themselves are admin-configured.
    /// <summary>"10 clients -> 100,000", "20 -> 200,000", etc. Goal = unique clients checked in this month (studio-wide).</summary>
    public List<KpiTier> HeadcountTiers { get; set; } = new();
    /// <summary>Goal = qualifying packages sold this month (studio-wide; kept from the legacy reception KPI).</summary>
    public List<KpiTier> PackageSalesTiers { get; set; } = new();
    /// <summary>Goal = Google reviews credited to this staff member this month (kept from the legacy reception KPI).</summary>
    public List<KpiTier> GoogleReviewTiers { get; set; } = new();
    public List<CustomKpiItem> CustomKpis { get; set; } = new();

    // ── Instructor ─────────────────────────────────────────────────
    public decimal MaxKpiAmount { get; set; } = 2_000_000m;
    public List<InstructorKpiCategory> Categories { get; set; } = new();
    /// <summary>Goal = classes this instructor taught this month — also computed live, never stored.</summary>
    public List<KpiTier> ClassCountBonusTiers { get; set; } = new();
}
