using SoulPilates.Core.DTOs;
using SoulPilates.Core.Interfaces;

namespace SoulPilates.Tests.TestHelpers;

/// <summary>
/// No-op <see cref="IEmailService"/> for unit/integration tests that don't
/// need to verify email delivery. All methods return completed tasks.
/// </summary>
public sealed class NoOpEmailService : IEmailService
{
    public Task SendGuestBookingConfirmationAsync(string toEmail, string clientName, string bookingReference,
        string className, string instructorName, DateTime classTime, string format,
        string? guestPhone = null, DateTime? endTime = null) => Task.CompletedTask;

    public Task SendBookingConfirmationAsync(string toEmail, string clientName, string bookingReference,
        string className, string instructorName, DateTime classTime, string format,
        DateTime? endTime = null) => Task.CompletedTask;

    public Task SendClassCancelledAsync(string toEmail, string clientName, string className, DateTime classTime)
        => Task.CompletedTask;

    public Task SendClassReminderAsync(string toEmail, string clientName, string bookingReference,
        string className, string instructorName, DateTime classTime, string format,
        DateTime? endTime, string reminderWindow) => Task.CompletedTask;

    public Task SendVerificationEmailAsync(string toEmail, string fullName, string token) => Task.CompletedTask;

    public Task SendPasswordResetEmailAsync(string toEmail, string fullName, string token) => Task.CompletedTask;

    public Task SendActivationEmailAsync(string toEmail, string fullName, string token) => Task.CompletedTask;

    public Task SendReviewRequestAsync(string toEmail, string clientName) => Task.CompletedTask;
    public Task SendBirthdayEmailAsync(string toEmail, string clientName) => Task.CompletedTask;
    public Task SendVipEmailAsync(string toEmail, string clientName) => Task.CompletedTask;
    public Task SendSuperVipEmailAsync(string toEmail, string clientName) => Task.CompletedTask;

    public Task SendReceiptAsync(string toEmail, string clientName, InvoiceReceiptModel receipt, byte[] pdfBytes)
        => Task.CompletedTask;

    public Task SendWaitlistPromotedAsync(string toEmail, string clientName, string bookingReference,
        string className, string instructorName, DateTime classTime, string format,
        DateTime? endTime) => Task.CompletedTask;

    public Task SendGenericAsync(string toEmail, string subject, string heading, string bodyText,
        string? ctaUrl = null, string? ctaLabel = null) => Task.CompletedTask;
}
