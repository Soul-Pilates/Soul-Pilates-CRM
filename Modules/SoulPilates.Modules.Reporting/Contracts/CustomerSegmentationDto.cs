namespace SoulPilates.Modules.Reporting.Contracts;

/// <summary>
/// One row of the customer-mix segmentation surface (P3-S04 / SOW §15.2 row
/// "Recurring vs. one-time customers"). The endpoint always returns three
/// rows in this order: RECURRING, ONE_TIME, DORMANT.
///
/// <para>
/// The frontend uses RECURRING + ONE_TIME for the doughnut chart's two slices
/// and the percentage table; DORMANT is rendered as a muted footnote so the
/// operator can see lapsed clients without them taking up chart real-estate.
/// </para>
///
/// <para>
/// <b>Recurring</b> = ≥ 2 attendances (BOOKED or CHECKED_IN) in the trailing
/// 90 days from the window's end. <b>One-time</b> = exactly 1. <b>Dormant</b> =
/// zero in the last 90 days but ≥ 1 historically. Threshold owner-approved
/// during Phase-3 kickoff (`Q3-NEW-1`).
/// </para>
/// </summary>
public class CustomerSegmentationDto
{
    /// <summary>
    /// Segment identifier. One of: <c>RECURRING</c>, <c>ONE_TIME</c>, <c>DORMANT</c>.
    /// Stable string keys (not an enum) so downstream consumers — Astro
    /// frontend, future CSV export, possible BI export — can match exactly
    /// without coupling to a generated TypeScript enum.
    /// </summary>
    public string Segment { get; set; } = string.Empty;

    /// <summary>Number of distinct clients in this segment.</summary>
    public int ClientCount { get; set; }

    /// <summary>
    /// Sum of <c>Invoice.TotalNet</c> for PAID invoices in the date window
    /// where <c>Invoice.ClientId</c> belongs to this segment. Anonymous /
    /// drop-in invoices (<c>ClientId</c> null/empty/24-zero ObjectId) are
    /// excluded — they have no client to bucket.
    /// </summary>
    public decimal RevenueVnd { get; set; }

    /// <summary>
    /// This segment's revenue as a fraction of <c>RecurringRevenue +
    /// OneTimeRevenue</c> (DORMANT excluded from denominator). Q3-S04-2 = (A)
    /// per spreadsheet convention: the headline ratio totals to 100% across
    /// the visible binary cohort. <c>0.0</c> when the binary-cohort revenue
    /// is zero (avoids divide-by-zero noise).
    /// </summary>
    public decimal RevenueShare { get; set; }

    /// <summary>
    /// Sum of attendances counted into this segment's bucketing (BOOKED +
    /// CHECKED_IN within the 90-day cohort window). Surfaced for operator
    /// sanity-check — clients × avg-classes ≈ this number — and ignored by
    /// the chart. Always <c>0</c> for DORMANT by definition.
    /// </summary>
    public int AttendanceCount { get; set; }
}
