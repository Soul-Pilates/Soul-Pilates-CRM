namespace SoulPilates.Modules.Reporting.Contracts;

/// <summary>
/// One row of the capacity-utilisation surface (P3-S06b / SOW §15.4 row
/// "Capacity utilisation" + §15.2 row "Avg Group Class Occupancy"). Returned
/// per <c>ClassBlueprint</c> for completed <b>group</b> sessions in the window.
///
/// <para>
/// <b>Format scope.</b> Only <c>CalendarSession.Format = "GROUP"</c>
/// counts. Private and Duo sessions have inherently different occupancy
/// dynamics (a 1-on-1 booking is either 0% or 100% occupied), and the
/// SOW §15.2 row title literally says "Avg Group Class Occupancy".
/// </para>
///
/// <para>
/// <b>Both denominators are surfaced</b> per Q3-S06b-1 default. The two
/// rates answer different operator questions:
/// <list type="bullet">
///   <item><description><see cref="CapacityRate"/> = <c>CheckedInCount / TotalCapacity</c> — "are we filling our seats?"</description></item>
///   <item><description><see cref="BookingFillRate"/> = <c>CheckedInCount / BookedCount</c> — "of the people who said yes, how many actually came?"</description></item>
/// </list>
/// Surfacing both is cheaper than picking one wrong; the chart shows them
/// as paired bars per blueprint.
/// </para>
///
/// <para>
/// <b>Numerator.</b> <see cref="CheckedInCount"/> includes only
/// <c>Status = "CHECKED_IN"</c> attendances. <see cref="BookedCount"/>
/// includes both <c>BOOKED</c> and <c>CHECKED_IN</c> — i.e. anyone who
/// confirmed a slot, regardless of whether they ultimately showed.
/// <c>RESERVED</c> / <c>NO_SHOW</c> / <c>LATE_CANCEL</c> / <c>CANCELLED</c>
/// are excluded from <see cref="BookedCount"/> by definition (a cancelled
/// or no-show booking shouldn't count as a "booked seat" for fill-rate).
/// </para>
/// </summary>
public class OccupancyDto
{
    /// <summary>Mongo ObjectId of the <c>ClassBlueprint</c>.</summary>
    public string BlueprintId { get; set; } = string.Empty;

    /// <summary>Display label denormalised from <c>CalendarSession.ClassName</c>.</summary>
    public string BlueprintName { get; set; } = string.Empty;

    /// <summary>Number of <c>CalendarSession</c>s with <c>Status="COMPLETED"</c> AND <c>Format="GROUP"</c> in the window for this blueprint.</summary>
    public int SessionsHeld { get; set; }

    /// <summary>Sum of <c>CalendarSession.Capacity</c> across <see cref="SessionsHeld"/>.</summary>
    public int TotalCapacity { get; set; }

    /// <summary>Count of <c>CHECKED_IN</c> attendances against those sessions.</summary>
    public int CheckedInCount { get; set; }

    /// <summary>Count of <c>BOOKED</c> + <c>CHECKED_IN</c> attendances against those sessions.</summary>
    public int BookedCount { get; set; }

    /// <summary><c>CheckedInCount / TotalCapacity</c> in <c>[0, 1]</c>. Zero when no capacity in window.</summary>
    public decimal CapacityRate { get; set; }

    /// <summary><c>CheckedInCount / BookedCount</c> in <c>[0, 1]</c>. Zero when no bookings in window.</summary>
    public decimal BookingFillRate { get; set; }
}
