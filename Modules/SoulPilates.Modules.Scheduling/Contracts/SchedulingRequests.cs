namespace SoulPilates.Modules.Scheduling.Contracts;

public class AddStudentRequest
{
    public string ClientId { get; set; } = null!;
    public string ClientName { get; set; } = null!;
    public string? ClientPhone { get; set; }
    public int Quantity { get; set; } = 1;
}

/// <summary>Request DTO for the inline attendee seat-quantity adjuster (card cmskphkyx…).</summary>
public class AdjustQuantityRequest
{
    /// <summary>The new total number of seats for this attendee (minimum 1).</summary>
    public int Quantity { get; set; } = 1;
}

/// <summary>Request DTO for splitting a multi-seat booking into individual bookings.</summary>
public class SplitBookingRequest
{
    /// <summary>The additional people (Quantity − 1 of them); the original booking keeps one seat.</summary>
    public List<SplitSeatDto> People { get; set; } = new();
}

/// <summary>SPM-79 — Request DTO for the admin reschedule of an existing booking.</summary>
public class AdminRescheduleBookingRequest
{
    /// <summary>The target session the booking should be moved to.</summary>
    public string NewSessionId { get; set; } = null!;
}

public class StatusUpdateRequest
{
    public string Status { get; set; } = null!;
}

/// <summary>SPM-70 — Request DTO for the "Block this class" toggle.</summary>
public class SessionBlockStatusRequest
{
    /// <summary>True to block the class (Status → BLOCKED); false to revert it.</summary>
    public bool Blocked { get; set; }
}

/// <summary>SPM — Request DTO for the per-class instructor commission override control.</summary>
public class SessionCommissionOverrideRequest
{
    /// <summary>
    /// Flat instructor commission (VND) for this class, or null to clear the
    /// override and revert to the computed rate/tier. Must be non-negative.
    /// </summary>
    public decimal? Amount { get; set; }
}

public class FlagUpdateRequest
{
    public bool IsFreeClass { get; set; }
    public bool CountsTowardsCommission { get; set; }
}

/// <summary>V2 — Request DTO for overriding a materialised session.</summary>
public class OverrideSessionRequest
{
    public string InstructorId { get; set; } = "";
    public string InstructorName { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string? FocusArea { get; set; }
    public string? DifficultyLevel { get; set; }
    public int Capacity { get; set; }
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public string? Note { get; set; }
    /// <summary>Optional status override (SCHEDULED, COMPLETED, NO_SHOW, CANCELLED).</summary>
    public string? Status { get; set; }
    /// <summary>
    /// SPM-91 — Optional per-session public-visibility override. When null the
    /// session's current IsPublic is preserved; when set it flips the session
    /// public/private. Defaults to true on the wire so legacy clients that omit
    /// the field keep sessions public.
    /// </summary>
    public bool? IsPublic { get; set; }
}

/// <summary>V2 — Request DTO for completing a freelance session.</summary>
public class FreelanceCompleteRequest
{
    public int Headcount { get; set; }
}

/// <summary>Request DTO for collecting a studio payment against a booking.</summary>
public class CollectBookingPaymentRequest
{
    public decimal Amount { get; set; }
    public string PaymentMethod { get; set; } = "CASH";
    public string? Notes { get; set; }
    /// <summary>Number of people who actually attended (≤ booked seats). Shrinks the
    /// booking and charges/deducts only for the attendees. Null = charge all seats.</summary>
    public int? AttendingSeats { get; set; }

    /// <summary>
    /// SPM — Optional discount applied at Collect time (front-desk manual price
    /// adjustment). <see cref="Amount"/> remains the NET amount actually
    /// collected/tendered; this is recorded separately so the resulting invoice
    /// carries a real TotalDiscount/LineDiscount (gross = Amount + DiscountAmount)
    /// instead of the discount silently vanishing with no audit trail — the bug
    /// behind SP-INV-260826-0002 and the earlier 2026-08-16 report.
    /// </summary>
    public decimal? DiscountAmount { get; set; }

    /// <summary>
    /// Optional split-tender lines. When supplied (≥1 line), the collected
    /// <see cref="Amount"/> is recorded as one Payment ledger row per line —
    /// validated to sum to <see cref="Amount"/> — so a single order paid across
    /// multiple methods credits each income stream its real share. Null/empty =
    /// the whole amount is recorded once via <see cref="PaymentMethod"/>.
    /// </summary>
    public List<PaymentSplitLine>? PaymentSplits { get; set; }
}

/// <summary>Request DTO for the atomic POS walk-in class checkout.</summary>
public class WalkInCheckoutRequest
{
    public string SessionId { get; set; } = null!;
    public string ClientId { get; set; } = null!;
    public decimal Amount { get; set; }
    public string PaymentMethod { get; set; } = "CASH";
    public string? Notes { get; set; }
    /// <summary>
    /// When PaymentMethod is PACKAGE_CREDIT, this identifies the wallet to debit.
    /// If null, the service auto-selects the best-fit active package for the session format.
    /// </summary>
    public string? PackageInstanceId { get; set; }

    /// <summary>
    /// Optional partner referral discount percentage (e.g. 0.10 = 10% off).
    /// When supplied, the instructor's commission is calculated against the
    /// net-of-discount class price rather than the full blueprint price.
    /// </summary>
    public decimal? ReferralDiscountPct { get; set; }
}
