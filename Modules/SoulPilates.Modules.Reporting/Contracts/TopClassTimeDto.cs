namespace SoulPilates.Modules.Reporting.Contracts;

/// <summary>
/// One bucket of the "Top group class times" analytics surface (SOW §15.2).
/// Each row represents a single (HourOfDay, Format) combination &mdash; e.g.
/// "GROUP at 11:00", "PRIVATE at 17:00" &mdash; aggregated across the date
/// window the operator selected.
/// </summary>
/// <remarks>
/// <para>
/// <strong>HourOfDay is in UTC</strong> for parity with the rest of the
/// analytics surface (P3-S02 KPI boundaries also use raw UTC). The
/// <c>Asia/Ho_Chi_Minh</c> shift is filed as a follow-up alongside the
/// existing P3-S02 TZ note.
/// </para>
/// <para>
/// <see cref="OccupancyPct"/> is computed as
/// <c>AttendedCount / (SessionsHeld * AvgCapacity) * 100</c>, with
/// <c>AvgCapacity</c> averaged across the held sessions. This avoids
/// punishing a popular hour where two of the slots got cancelled.
/// </para>
/// </remarks>
public class TopClassTimeDto
{
    /// <summary>0&ndash;23, UTC.</summary>
    public int HourOfDay { get; set; }

    /// <summary>"GROUP", "PRIVATE", or "MIXED" (when the bucket spans both).</summary>
    public string Format { get; set; } = "MIXED";

    /// <summary>Count of attendances with <c>Status &isin; {BOOKED, CHECKED_IN}</c> in window.</summary>
    public int BookingCount { get; set; }

    /// <summary>Subset of <see cref="BookingCount"/>: attendances with <c>Status == "CHECKED_IN"</c>.</summary>
    public int AttendedCount { get; set; }

    /// <summary>Number of <c>CalendarSession</c> rows held in this hour bucket within window (CANCELLED / BLOCKED excluded).</summary>
    public int SessionsHeld { get; set; }

    /// <summary>0&ndash;100. Returns 0 when <see cref="SessionsHeld"/> is 0 (avoids divide-by-zero).</summary>
    public decimal OccupancyPct { get; set; }
}
