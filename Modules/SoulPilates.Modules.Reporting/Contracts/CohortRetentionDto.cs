namespace SoulPilates.Modules.Reporting.Contracts;

/// <summary>
/// One row of the cohort retention heat-map. Each row represents a cohort
/// (month-of-acquisition) and carries a fixed-length list of cells covering
/// M0…M{horizon-1} retention buckets.
///
/// <para>
/// "Acquired" is defined by P4-S08-Q1 (default A) as the year-month of the
/// client's first <c>BOOKED</c>/<c>CHECKED_IN</c> attendance, falling back
/// to <c>Client.CreatedAt</c> when the client has never attended. See
/// <see cref="SoulPilates.Modules.Reporting.Contracts.IAnalyticsService.GetCohortRetentionAsync"/>.
/// </para>
/// </summary>
public class CohortRetentionDto
{
    /// <summary>Cohort key in <c>"yyyy-MM"</c> form, e.g. <c>"2026-04"</c>.</summary>
    public string CohortMonth { get; set; } = "";

    /// <summary>Display label, e.g. <c>"Apr 2026"</c>.</summary>
    public string CohortLabel { get; set; } = "";

    /// <summary>
    /// Strict cohort size (clients whose first-attendance / fallback month is
    /// this row). This is the denominator for every cell in the row and does
    /// not change over time — P4-S08-Q6 default A.
    /// </summary>
    public int CohortSize { get; set; }

    /// <summary>One cell per month offset, ordered M0 → M{horizon-1}.</summary>
    public List<CohortRetentionCellDto> Cells { get; set; } = new();
}

/// <summary>
/// A single retention-matrix cell.
/// </summary>
public class CohortRetentionCellDto
{
    /// <summary>0 = signup month, 1 = next month, …, horizon-1.</summary>
    public int MonthOffset { get; set; }

    /// <summary>
    /// Number of cohort members with ≥1 BOOKED/CHECKED_IN attendance in this
    /// month offset. Always zero for future cells (see <see cref="RetentionPct"/>).
    /// </summary>
    public int ActiveClients { get; set; }

    /// <summary>
    /// Percentage retained against the strict cohort size, 0..100 rounded
    /// to 1dp. <b>-1</b> is a sentinel meaning "future cell — not yet
    /// computable"; the UI renders these as a muted dash.
    /// </summary>
    public decimal RetentionPct { get; set; }
}
