namespace SoulPilates.Modules.Payroll.Contracts;

/// <summary>Request DTO for instructor self-service reschedule.</summary>
public class InstructorBlockStatusRequest
{
    public bool Blocked { get; set; }
}

public class InstructorRescheduleRequest
{
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public int? Capacity { get; set; }
    public string? Note { get; set; }
}

/// <summary>
/// SPM-79 — Request DTO for an instructor rescheduling one of their booked
/// attendees onto a different session. <see cref="CurrentSessionId"/> is the
/// session the booking is currently on (used for the ownership / roster check);
/// <see cref="NewSessionId"/> is the target session to move it to.
/// </summary>
public class InstructorRescheduleBookingRequest
{
    /// <summary>The session the booking currently sits on (must be taught by the caller).</summary>
    public string CurrentSessionId { get; set; } = null!;

    /// <summary>The target session the booking should be moved to.</summary>
    public string NewSessionId { get; set; } = null!;
}

/// <summary>SPM-83 — Request DTO for the instructor quick-add (existing client, unpaid).</summary>
public class InstructorAddStudentRequest
{
    public string ClientId { get; set; } = null!;
    public string ClientName { get; set; } = null!;
    public string? ClientPhone { get; set; }
    public int Quantity { get; set; } = 1;
}

/// <summary>SPM-106 — Request DTO for an instructor transferring an upcoming session to another instructor.</summary>
public class InstructorTransferRequest
{
    /// <summary>Staff id of the instructor the session is being handed off to.</summary>
    public string NewInstructorId { get; set; } = null!;

    /// <summary>Optional display name override; resolved from Staff when omitted.</summary>
    public string? NewInstructorName { get; set; }

    /// <summary>Optional note recorded as the session's override note.</summary>
    public string? Note { get; set; }
}
