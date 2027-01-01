namespace SoulPilates.Modules.Scheduling.Contracts;

public interface IBookingEmail
{
    Task SendBookingConfirmationAsync(string toEmail, string clientName, string bookingReference,
        string className, string instructorName, DateTime classTime, string format,
        DateTime? endTime = null);
    Task SendClassCancelledAsync(string toEmail, string clientName, string className, DateTime classTime);
    /// <summary>
    /// P4-S02 — Notify the customer that their waitlist entry was promoted
    /// to a reserved seat. Same <c>RESERVED</c>-state semantics as
    /// <see cref="SendBookingConfirmationAsync"/>, with an extra opening
    /// paragraph explaining the promotion. Fires an <c>.ics</c> invite
    /// reusing the (newly-issued) booking reference so the client's
    /// calendar app gets a fresh event entry.
    /// </summary>
    Task SendWaitlistPromotedAsync(string toEmail, string clientName, string bookingReference,
        string className, string instructorName, DateTime classTime, string format,
        DateTime? endTime);

    /// <summary>
    /// Guest variant of the booking confirmation. Same booking details as
    /// <see cref="SendBookingConfirmationAsync"/> plus a call-to-action section
    /// encouraging the guest to finish creating their account (to see history,
    /// cancel/reschedule, and buy packages). The CTA button links to the
    /// registration flow pre-filled with the guest's name/email/phone.
    /// </summary>
    Task SendGuestBookingConfirmationAsync(string toEmail, string clientName, string bookingReference,
        string className, string instructorName, DateTime classTime, string format,
        string? guestPhone = null, DateTime? endTime = null);
}
