namespace SoulPilates.Modules.Reporting.Contracts;

/// <summary>
/// One row of the booking-lead-time histogram (P3-S06b / SOW §15.4 row
/// "Booking-lead-time histogram"). The card shows exactly five rows in
/// the order defined by <see cref="BookingLeadTimeBuckets.OrderedKeys"/>.
///
/// <para>
/// <b>Lead time</b> is computed as <c>session.StartTime - attendance.BookedAt</c>
/// (UTC), bucketed into the five canonical bands. Negative lead times
/// (booked-after-session-started — should never happen but defensive) are
/// rolled into <c>SAME_DAY</c>.
/// </para>
///
/// <para>
/// <b>Population per Q3-S06b-3 = (B):</b> only <c>BOOKED</c> +
/// <c>CHECKED_IN</c> attendances against sessions that started in the
/// window. <c>NO_SHOW</c> / <c>LATE_CANCEL</c> / <c>CANCELLED</c> /
/// <c>RESERVED</c> are excluded — the histogram measures actual
/// attendances, not intentions. (The spec acknowledges (A) "include
/// CANCELLED to measure intent" as a defensible alternative; defaulted
/// to (B) because that's what the operator's spreadsheet rolls up.)
/// </para>
///
/// <para>
/// <b>Empty buckets are emitted with zero counts</b> so the X-axis stays
/// consistent across months — the histogram should always be exactly five
/// bars wide, even when the operator picks a sparse window.
/// </para>
/// </summary>
public class BookingLeadTimeDto
{
    /// <summary>One of <see cref="BookingLeadTimeBuckets.OrderedKeys"/>.</summary>
    public string BucketKey { get; set; } = string.Empty;

    /// <summary>Human-readable label, e.g. <c>"Same day"</c>, <c>"1–2 days"</c>.</summary>
    public string BucketLabel { get; set; } = string.Empty;

    /// <summary>Number of qualifying attendances whose lead time falls in this bucket.</summary>
    public int BookingCount { get; set; }

    /// <summary><c>BookingCount / sum(BookingCount)</c> in <c>[0, 1]</c>, rounded to 4dp. Zero when the window has no qualifying bookings at all.</summary>
    public decimal Share { get; set; }
}

/// <summary>
/// Canonical lead-time buckets. The five-bucket boundaries (Q3-S06b-2 = A)
/// are tuned to boutique-studio booking patterns: most bookings happen in
/// the 1–7 day range; the long tail collapses into a single <c>15+</c>
/// bucket. Storing the order here as a single source of truth means the
/// service, tests, and frontend all agree on the order without
/// duplicating string lists.
/// </summary>
public static class BookingLeadTimeBuckets
{
    public const string SameDay = "SAME_DAY";
    public const string OneToTwoDays = "1_2_DAYS";
    public const string ThreeToSevenDays = "3_7_DAYS";
    public const string EightToFourteenDays = "8_14_DAYS";
    public const string FifteenPlusDays = "15_PLUS_DAYS";

    /// <summary>Fixed render order — DO NOT reorder, the histogram X-axis depends on this.</summary>
    public static readonly string[] OrderedKeys =
    {
        SameDay, OneToTwoDays, ThreeToSevenDays, EightToFourteenDays, FifteenPlusDays,
    };

    /// <summary>
    /// Maps a lead time (in days) to its canonical bucket key.
    /// Negative values are clamped to <see cref="SameDay"/> defensively
    /// (booked after session started — shouldn't happen but the analytic
    /// must not throw on weird historical data).
    /// </summary>
    public static string ClassifyDays(double leadDays) =>
        leadDays < 1 ? SameDay
      : leadDays < 3 ? OneToTwoDays    // 1–2 days inclusive
      : leadDays < 8 ? ThreeToSevenDays // 3–7 days inclusive
      : leadDays < 15 ? EightToFourteenDays // 8–14 days inclusive
      : FifteenPlusDays;

    /// <summary>Display label for each bucket key.</summary>
    public static string LabelFor(string key) => key switch
    {
        SameDay => "Same day",
        OneToTwoDays => "1–2 days",
        ThreeToSevenDays => "3–7 days",
        EightToFourteenDays => "8–14 days",
        FifteenPlusDays => "15+ days",
        _ => key,
    };
}
