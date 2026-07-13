namespace SoulPilates.Core.DTOs;

/// <summary>
/// P3-S10 — projection of a <see cref="SoulPilates.Core.Entities.CalendarSession"/>
/// for the instructor self-service portal. Carries enough info for the
/// instructor to prep the class without leaking client contact details.
/// </summary>
public class InstructorScheduleEntryDto
{
    public string SessionId { get; set; } = null!;
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }

    public string ClassName { get; set; } = "";
    public string Format { get; set; } = "GROUP";
    public string Status { get; set; } = "SCHEDULED";

    public int Capacity { get; set; }
    public int CurrentBookings { get; set; }

    /// <summary>
    /// Redacted client roster. Q3-S10-6 default (A): client name only.
    /// Phone, email, and any payment data live admin-side and are
    /// intentionally absent from this DTO.
    /// </summary>
    public List<InstructorScheduleRosterEntryDto> Roster { get; set; } = new();
}

public class InstructorScheduleRosterEntryDto
{
    /// <summary>Display name only. Falls back to "Guest" when missing.</summary>
    public string ClientName { get; set; } = "Guest";

    /// <summary>"BOOKED", "CHECKED_IN", "NO_SHOW", "LATE_CANCEL", "CANCELLED".</summary>
    public string Status { get; set; } = "BOOKED";

    /// <summary>So the instructor can confirm against the comp-class list.</summary>
    public bool IsFreeClass { get; set; }

    /// <summary>
    /// Free-text goal the client noted at booking time. Useful prep
    /// for the instructor (e.g. "recovering from a shoulder injury").
    /// </summary>
    public string? Goals { get; set; }
}
