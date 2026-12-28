namespace SoulPilates.Modules.Notifications.Contracts;

/// <summary>
/// Cross-feature catalogue of notification kinds the publisher knows how to
/// emit. Categories are the granularity at which:
///   1. Admins toggle defaults on/off in <c>NotificationRule</c> (per-role).
///   2. Individual users override the defaults in their profile.
///   3. The publisher decides whether to fall back to email.
///
/// Add new entries here whenever a new trigger is wired; the per-role matrix
/// + per-user preferences will surface the new toggle automatically.
/// </summary>
public enum NotificationCategory
{
    /// <summary>A customer reserved a spot in an instructor's class.</summary>
    NewBooking = 1,

    /// <summary>15-minute pre-class ping for the instructor.</summary>
    ClassReminder = 2,

    /// <summary>Customer didn't check in and was marked NO_SHOW.</summary>
    NoShow = 3,

    /// <summary>Payment recorded at the till / Stripe webhook fired.</summary>
    PaymentReceived = 4,

    /// <summary>New customer record was created.</summary>
    NewClient = 5,

    /// <summary>A reimbursement to the recipient was marked settled.</summary>
    ReimbursementSettled = 6,

    /// <summary>Stock dropped below the low-water mark.</summary>
    LowStock = 7,

    /// <summary>A booking was cancelled (customer self-service or admin whole-session cancel).</summary>
    BookingCancelled = 8,

    /// <summary>A booking was moved to a different session (customer self-service reschedule).</summary>
    BookingRescheduled = 9,

    /// <summary>A class was re-assigned to a different instructor; the newly-assigned instructor is notified.</summary>
    ClassReassigned = 10,

    /// <summary>Operator-fired test ping (used by the Settings page button).</summary>
    Test = 99,
}
