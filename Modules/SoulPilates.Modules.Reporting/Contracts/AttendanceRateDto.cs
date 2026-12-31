namespace SoulPilates.Modules.Reporting.Contracts;

/// <summary>
/// One row of the attendance-health-rates surface (P3-S06a / SOW §15.4 rows
/// "No-show rate" + "Late-cancel rate"). Returned per-group based on the
/// caller's chosen <c>groupBy</c> dimension (<c>instructor</c>,
/// <c>blueprint</c>, or <c>timeSlot</c>).
///
/// <para>
/// <b>Denominator policy.</b> <see cref="AttendanceCount"/> only includes
/// attendances against <see cref="Entities.CalendarSession"/>s with
/// <c>Status = "COMPLETED"</c> in the window — sessions that the studio
/// cancelled don't penalise an instructor's no-show rate. Within those
/// sessions, the denominator counts <c>BOOKED</c>, <c>CHECKED_IN</c>,
/// <c>NO_SHOW</c>, <c>LATE_CANCEL</c>, and <c>CANCELLED</c> attendances —
/// i.e. anyone who got past the "confirmed" threshold. <c>RESERVED</c>
/// attendances are excluded; the customer never confirmed intent so a
/// reserved-then-abandoned slot doesn't punish anyone.
/// </para>
///
/// <para>
/// <b>Cutoff for LATE_CANCEL is settings-driven, not hardcoded.</b> The
/// <c>Status = "LATE_CANCEL"</c> flag is set at booking-cancellation time
/// in <see cref="Services.CustomerBookingService.CancelBookingAsync"/> using
/// <see cref="Entities.GlobalSettings.CancelWindowHoursGroup"/> /
/// <see cref="Entities.GlobalSettings.CancelWindowHoursPrivate"/>. The
/// analytics layer is a pure read-only consumer — we never re-derive the
/// cutoff (Q3-S06a-1 = A).
/// </para>
/// </summary>
public class AttendanceRateDto
{
    /// <summary>
    /// Stable key for the group:
    /// <list type="bullet">
    ///   <item><description><c>instructor</c>: <c>InstructorId</c> (Mongo ObjectId).</description></item>
    ///   <item><description><c>blueprint</c>: <c>ClassBlueprintId</c> (Mongo ObjectId).</description></item>
    ///   <item><description><c>timeSlot</c>: <c>"HH"</c> hour-of-day in <b>UTC</b> (e.g. <c>"09"</c> = 09:00–09:59 UTC). Folds into the existing <c>_studioTz</c> follow-up tracked in <c>followups.md</c>.</description></item>
    /// </list>
    /// </summary>
    public string GroupKey { get; set; } = string.Empty;

    /// <summary>Display label: instructor name, class name, or "HH:00" UTC string.</summary>
    public string GroupLabel { get; set; } = string.Empty;

    /// <summary>Number of <c>CalendarSession</c>s with <c>Status = "COMPLETED"</c> in the window for this group.</summary>
    public int CompletedSessions { get; set; }

    /// <summary>Total attendances against those sessions excluding <c>RESERVED</c>.</summary>
    public int AttendanceCount { get; set; }

    public int NoShowCount { get; set; }
    public int LateCancelCount { get; set; }

    /// <summary><c>NoShowCount / AttendanceCount</c> in <c>[0, 1]</c>. Zero when <see cref="AttendanceCount"/> is zero.</summary>
    public decimal NoShowRate { get; set; }

    /// <summary><c>LateCancelCount / AttendanceCount</c> in <c>[0, 1]</c>. Zero when <see cref="AttendanceCount"/> is zero.</summary>
    public decimal LateCancelRate { get; set; }
}
