using System.Threading.Tasks;
using SoulPilates.Core.DTOs;

namespace SoulPilates.Core.Interfaces;

public interface IEmailService : IAccountEmail, IBookingEmail, IPackageEmail, IReceiptEmail
{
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
}
