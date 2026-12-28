using System.Threading.Tasks;
using SoulPilates.Core.DTOs;

namespace SoulPilates.Core.Interfaces;

public interface IEmailService : IAccountEmail, IBookingEmail, IPackageEmail
{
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

    /// <summary>
    /// Send a class-reminder email for an upcoming booking. P3-S08 —
    /// dispatched by the hourly <c>BookingReminderBackgroundService</c>.
    /// The implementation attaches an <c>.ics</c> invite reusing the
    /// original booking's UID so calendar clients reconcile rather
    /// than duplicate the event.
    /// </summary>
    /// <param name="reminderWindow">
    /// Window identifier — either <c>"24h"</c> or <c>"1h"</c>. Drives
    /// the subject-line copy (<c>"Tomorrow at the studio"</c> vs
    /// <c>"Class starts in 1 hour"</c>) and the body emphasis.
    /// </param>
    Task SendClassReminderAsync(string toEmail, string clientName, string bookingReference,
        string className, string instructorName, DateTime classTime, string format,
        DateTime? endTime, string reminderWindow);

    /// <summary>Post-first-class review request — sent ~2h after a client's first class, linking to the studio's Google review page.</summary>
    Task SendReviewRequestAsync(string toEmail, string clientName);

    /// <summary>Birthday greeting — sent once on the client's birthday by the daily birthday job.</summary>
    Task SendBirthdayEmailAsync(string toEmail, string clientName);

    /// <summary>Sent once when a client first reaches VIP status.</summary>
    Task SendVipEmailAsync(string toEmail, string clientName);

    /// <summary>Sent once when a client first reaches Super VIP status.</summary>
    Task SendSuperVipEmailAsync(string toEmail, string clientName);

    /// <summary>
    /// Send the studio receipt to the customer with the rendered PDF attached.
    /// Implementations are fire-and-forget safe: when SMTP is disabled, the bytes
    /// are silently dropped so callers can pass <c>_ = SendReceiptAsync(...)</c>
    /// without worrying about throwing in the production-disabled path.
    /// </summary>
    Task SendReceiptAsync(string toEmail, string clientName, InvoiceReceiptModel receipt, byte[] pdfBytes);
}
