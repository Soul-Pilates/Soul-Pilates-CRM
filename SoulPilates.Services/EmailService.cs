using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Threading.Tasks;
using System.Collections.Generic;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Services.Email;

namespace SoulPilates.Services;

/// <summary>
/// SMTP-backed transactional email service. Templates were polished in
/// P3-S07: shared chrome lives in <see cref="EmailTemplateHelper"/>,
/// calendar invites are emitted by <see cref="IcsCalendarBuilder"/>.
///
/// <para>
/// All public methods follow the same disabled-mode-no-op contract:
/// when SMTP is disabled (or the recipient is blank) the call silently
/// returns. Callers can <c>_ = SendXAsync(...)</c> fire-and-forget
/// safely without worrying about exceptions in the production-disabled
/// path.
/// </para>
/// </summary>
public class EmailService : IEmailService
{
    private readonly string _smtpHost;
    private readonly int _smtpPort;
    private readonly string _smtpUser;
    private readonly string _smtpPass;
    private readonly string _fromEmail;
    private readonly string _fromName;
    private readonly bool _enabled;
    // ── Email test-mode safety net ──
    // When _testMode is on, real customers never receive mail: every message is
    // either redirected to _testRedirectTo (with the intended recipient shown in
    // the subject) or suppressed. Addresses in _testAllowlist are exempt (they
    // still get the real email) so you can safely test end-to-end to your own inbox.
    private readonly bool _testMode;
    private readonly string _testRedirectTo;
    private readonly HashSet<string> _testAllowlist;
    private readonly ISettingsService? _settingsService;
    private readonly IEmailLogService? _emailLogService;

    /// <summary>
    /// Studio wall-clock timezone. Session times are stored in UTC, but customers
    /// must see Vietnam local time (UTC+7) in emails — otherwise a 5:00 PM class
    /// reads as 10:00 AM. Falls back to a fixed +7 offset if the tz database entry
    /// isn't present on the host.
    /// </summary>
    private static readonly TimeZoneInfo StudioTz = ResolveStudioTz();
    private static TimeZoneInfo ResolveStudioTz()
    {
        foreach (var id in new[] { "Asia/Ho_Chi_Minh", "SE Asia Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch { }
        }
        return TimeZoneInfo.CreateCustomTimeZone("VN+7", TimeSpan.FromHours(7), "Vietnam", "Vietnam");
    }

    /// <summary>Convert a stored UTC session time to studio-local wall-clock time.</summary>
    private static DateTime StudioLocal(DateTime classTime)
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(classTime, DateTimeKind.Utc), StudioTz);
    private readonly ILogger<EmailService> _logger;

    /// <summary>
    /// Base URL of the customer-facing Astro site, read from
    /// <c>PublicSite:BaseUrl</c> at construction (env-driven in prod via
    /// <c>PUBLIC_APP_URL</c>; <c>http://localhost:4321</c> by default for
    /// local dev). Trailing slashes are trimmed so concatenation below is
    /// always well-formed. All transactional emails route their CTAs and
    /// deep-links through this single value — there are no hardcoded host
    /// strings anywhere in this file.
    /// </summary>
    private readonly string _publicBaseUrl;

    /// <summary>Customer-portal CTA target ("View your account") shown at the bottom of receipt + waitlist emails.</summary>
    private string CustomerPortalUrl => $"{_publicBaseUrl}/account";

    public EmailService(IConfiguration configuration, ILogger<EmailService> logger, ISettingsService? settingsService = null, IEmailLogService? emailLogService = null)
    {
        _logger = logger;
        _emailLogService = emailLogService;
        var section = configuration.GetSection("SmtpSettings");
        _smtpHost = section["Host"] ?? "smtp.gmail.com";
        _smtpPort = int.Parse(section["Port"] ?? "587");
        _smtpUser = section["Username"] ?? "";
        _smtpPass = section["Password"] ?? "";
        _fromEmail = section["FromEmail"] ?? "noreply@soulpilates.com.vn";
        _fromName = section["FromName"] ?? "Soul Pilates Da Nang";
        _enabled = bool.Parse(section["Enabled"] ?? "false");
        _testMode = bool.Parse(section["TestMode"] ?? "false");
        _testRedirectTo = section["TestRedirectTo"] ?? "";
        _testAllowlist = (section["TestAllowlist"] ?? "")
            .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(a => a.Trim().ToLowerInvariant())
            .ToHashSet();
        _settingsService = settingsService;

        // PublicSite:BaseUrl drives every absolute link emitted by this
        // service. We trim trailing slashes so callers can compose paths as
        // $"{_publicBaseUrl}/verify-email?..." without worrying about "//"
        // in the final URL.
        var rawBase = configuration["PublicSite:BaseUrl"];
        _publicBaseUrl = string.IsNullOrWhiteSpace(rawBase)
            ? "http://localhost:4321"
            : rawBase.TrimEnd('/');
    }

    public async Task SendBookingConfirmationAsync(string toEmail, string clientName, string bookingReference,
        string className, string instructorName, DateTime classTime, string format,
        DateTime? endTime = null)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(toEmail)) return;
        if (!await IsTemplateEnabledAsync(EmailTemplateIds.BookingConfirmation)) return;

        // Default fallback if the caller didn't supply an end-time.
        // BookingController passes session.EndTime so this branch is
        // only hit by legacy callers (e.g. tests).
        var startUtc = DateTime.SpecifyKind(classTime, DateTimeKind.Utc);
        var endUtc = endTime.HasValue
            ? DateTime.SpecifyKind(endTime.Value, DateTimeKind.Utc)
            : startUtc.AddHours(1);

        var dateStr = StudioLocal(classTime).ToString("dddd, dd MMM yyyy");
        var timeStr = StudioLocal(classTime).ToString("hh:mm tt");

        // HTML-encode every user-supplied field — names, class titles,
        // and instructor names all come from external input. Was a
        // latent issue before P3-S07; locked down here.
        var safeClient = EmailTemplateHelper.EncodeText(clientName);
        var safeRef = EmailTemplateHelper.EncodeText(bookingReference);
        var safeClass = EmailTemplateHelper.EncodeText(className);
        var safeFormat = EmailTemplateHelper.EncodeText(format);
        var safeInstructor = EmailTemplateHelper.EncodeText(instructorName);

        // Resolve the cancel window dynamically from settings.
        // Uses the *most restrictive* general window for the session format
        // (credit tier). If settings can't be loaded, falls back to 3h.
        var cancelHrs = 3;
        if (_settingsService != null)
        {
            try
            {
                var settings = await _settingsService.GetAsync();
                cancelHrs = format == "PRIVATE"
                    ? settings.CancelWindowHoursCreditPrivate
                    : settings.CancelWindowHoursCreditGroup;
            }
            catch { /* swallow — email is fire-and-forget */ }
        }

        // SPM-76 — substitution dictionaries. Body values are pre-encoded above;
        // the {Token} keys match EmailTemplateDefaults.BookingConfirmationBody.
        // The subject uses the RAW (unencoded) class name, matching legacy output.
        var bodyValues = new Dictionary<string, string>
        {
            ["ClientName"] = safeClient,
            ["BookingReference"] = safeRef,
            ["ClassName"] = safeClass,
            ["Format"] = safeFormat,
            ["Date"] = dateStr,
            ["Time"] = timeStr,
            ["Instructor"] = safeInstructor,
            ["CancelHours"] = cancelHrs.ToString(),
        };
        var subjectValues = new Dictionary<string, string> { ["ClassName"] = className };

        var (subject, inner) = await ResolveTemplateAsync(
            EmailTemplateIds.BookingConfirmation,
            defaultSubject: "Booking Confirmed — {ClassName} | Xác nhận đặt lịch — Soul Pilates",
            defaultBody: EmailTemplateDefaults.BookingConfirmationBody,
            subjectValues: subjectValues,
            bodyValues: bodyValues);

        var body = EmailTemplateHelper.Layout(
            heading: "Booking Confirmed ✓",
            subtitleVi: "Đặt lịch thành công!",
            innerHtml: inner);

        // Build the .ics calendar invite. UID format
        // "{bookingReference}@soulpilates.com.vn" lets us emit a matching
        // METHOD:CANCEL later if the booking is cancelled — calendar
        // clients reconcile by UID.
        var icsBytes = IcsCalendarBuilder.BuildEventInvite(
            uid: $"{bookingReference}@soulpilates.com.vn",
            startUtc: startUtc,
            endUtc: endUtc,
            summary: $"{className} — {instructorName}",
            description: $"Soul Pilates Da Nang · {format} · Reference {bookingReference}",
            location: EmailTemplateHelper.StudioLocation);

        var icsAttachment = new Attachment(
            new MemoryStream(icsBytes),
            $"soul-pilates-{bookingReference}.ics",
            "text/calendar");

        await SendEmailAsync(toEmail, subject, body, icsAttachment);
    }

    public async Task SendGuestBookingConfirmationAsync(string toEmail, string clientName, string bookingReference,
        string className, string instructorName, DateTime classTime, string format,
        string? guestPhone = null, DateTime? endTime = null)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(toEmail)) return;
        if (!await IsTemplateEnabledAsync(EmailTemplateIds.BookingConfirmation)) return;

        var startUtc = DateTime.SpecifyKind(classTime, DateTimeKind.Utc);
        var endUtc = endTime.HasValue
            ? DateTime.SpecifyKind(endTime.Value, DateTimeKind.Utc)
            : startUtc.AddHours(1);

        var dateStr = StudioLocal(classTime).ToString("dddd, dd MMM yyyy");
        var timeStr = StudioLocal(classTime).ToString("hh:mm tt");

        var safeClient = EmailTemplateHelper.EncodeText(clientName);
        var safeRef = EmailTemplateHelper.EncodeText(bookingReference);
        var safeClass = EmailTemplateHelper.EncodeText(className);
        var safeFormat = EmailTemplateHelper.EncodeText(format);
        var safeInstructor = EmailTemplateHelper.EncodeText(instructorName);

        var cancelHrs = 3;
        if (_settingsService != null)
        {
            try
            {
                var settings = await _settingsService.GetAsync();
                cancelHrs = format == "PRIVATE"
                    ? settings.CancelWindowHoursCreditPrivate
                    : settings.CancelWindowHoursCreditGroup;
            }
            catch { /* swallow — email is fire-and-forget */ }
        }

        var bodyValues = new Dictionary<string, string>
        {
            ["ClientName"] = safeClient,
            ["BookingReference"] = safeRef,
            ["ClassName"] = safeClass,
            ["Format"] = safeFormat,
            ["Date"] = dateStr,
            ["Time"] = timeStr,
            ["Instructor"] = safeInstructor,
            ["CancelHours"] = cancelHrs.ToString(),
        };
        var subjectValues = new Dictionary<string, string> { ["ClassName"] = className };

        var (subject, inner) = await ResolveTemplateAsync(
            EmailTemplateIds.BookingConfirmation,
            defaultSubject: "Booking Confirmed — {ClassName} | Xác nhận đặt lịch — Soul Pilates",
            defaultBody: EmailTemplateDefaults.BookingConfirmationBody,
            subjectValues: subjectValues,
            bodyValues: bodyValues);

        // Build the account-creation CTA, pre-filling the guest's details so the
        // registration flow only asks them for a password.
        var query = new List<string> { "redirect=" + Uri.EscapeDataString("/my-bookings") };
        if (!string.IsNullOrWhiteSpace(clientName))
            query.Add("name=" + Uri.EscapeDataString(clientName));
        if (!string.IsNullOrWhiteSpace(toEmail))
            query.Add("email=" + Uri.EscapeDataString(toEmail));
        if (!string.IsNullOrWhiteSpace(guestPhone))
            query.Add("phone=" + Uri.EscapeDataString(guestPhone));
        var registerUrl = $"{_publicBaseUrl}/register?{string.Join("&", query)}";

        var ctaHtml = $@"
<div style=""margin:28px 0 8px;padding:20px 22px;background:#FBF3EC;border:1px solid #F0DCC8;border-radius:10px;"">
  <p style=""margin:0 0 6px;font-weight:700;color:#1a1a1a;font-family:Arial,sans-serif;"">Want to manage this booking?</p>
  <p style=""margin:0 0 14px;font-size:14px;color:#555555;font-family:Arial,sans-serif;"">Create your free account to see your booking history, cancel or reschedule this class, and buy class packages &mdash; all in one place. It only takes a minute.</p>
  <p style=""text-align:center;margin:0 0 6px;""><a href=""{registerUrl}"" style=""background:#EA6A24;color:#ffffff;padding:13px 28px;border-radius:8px;text-decoration:none;font-weight:600;display:inline-block;font-family:Arial,sans-serif;"">Finish creating my account</a></p>
  <p style=""margin:10px 0 0;font-size:12px;color:#999999;font-family:Arial,sans-serif;"">Tạo tài khoản để xem lịch sử đặt lớp, hủy hoặc đổi lịch, và mua gói tập.</p>
</div>";

        var body = EmailTemplateHelper.Layout(
            heading: "Booking Confirmed ✓",
            subtitleVi: "Đặt lịch thành công!",
            innerHtml: inner + ctaHtml);

        var icsBytes = IcsCalendarBuilder.BuildEventInvite(
            uid: $"{bookingReference}@soulpilates.com.vn",
            startUtc: startUtc,
            endUtc: endUtc,
            summary: $"{className} — {instructorName}",
            description: $"Soul Pilates Da Nang · {format} · Reference {bookingReference}",
            location: EmailTemplateHelper.StudioLocation);

        var icsAttachment = new Attachment(
            new MemoryStream(icsBytes),
            $"soul-pilates-{bookingReference}.ics",
            "text/calendar");

        await SendEmailAsync(toEmail, subject, body, icsAttachment);
    }

    public async Task SendClassCancelledAsync(string toEmail, string clientName, string className, DateTime classTime)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(toEmail)) return;
        if (!await IsTemplateEnabledAsync(EmailTemplateIds.ClassCancelled)) return;

        var dateStr = StudioLocal(classTime).ToString("dddd, dd MMM yyyy");
        var timeStr = StudioLocal(classTime).ToString("hh:mm tt");

        var safeClient = EmailTemplateHelper.EncodeText(clientName);
        var safeClass = EmailTemplateHelper.EncodeText(className);

        // SPM-76 — substitution. {BookingUrl} is a code-controlled absolute link.
        var bodyValues = new Dictionary<string, string>
        {
            ["ClientName"] = safeClient,
            ["ClassName"] = safeClass,
            ["Date"] = dateStr,
            ["Time"] = timeStr,
            ["BookingUrl"] = $"{_publicBaseUrl}/booking",
        };
        var subjectValues = new Dictionary<string, string> { ["ClassName"] = className };

        var (subject, inner) = await ResolveTemplateAsync(
            EmailTemplateIds.ClassCancelled,
            defaultSubject: "Class Cancelled — {ClassName} | Lớp học đã bị hủy — Soul Pilates",
            defaultBody: EmailTemplateDefaults.ClassCancelledBody,
            subjectValues: subjectValues,
            bodyValues: bodyValues);

        var body = EmailTemplateHelper.Layout(
            heading: "<span style='color: #C44B4B;'>Class Cancelled</span>",
            subtitleVi: "Lớp học đã bị hủy",
            innerHtml: inner);

        // Q3-S07-3 = A: attach a METHOD:CANCEL .ics with the same UID
        // shape as the original invite so the client's calendar app
        // self-cleans. We don't have the booking reference here — the
        // class cancellation is studio-side, affecting every attendee
        // — so we synthesize a UID from the session-identifying bits.
        // This is best-effort: if it doesn't match the original UID
        // exactly (e.g. because the attendee booked via a different
        // path that uses a different format) the calendar entry won't
        // auto-remove, but the email itself is still useful.
        var startUtc = DateTime.SpecifyKind(classTime, DateTimeKind.Utc);
        var icsBytes = IcsCalendarBuilder.BuildEventCancellation(
            uid: $"{startUtc:yyyyMMddTHHmmss}-{className.GetHashCode():X}@soulpilates.com.vn",
            startUtc: startUtc,
            endUtc: startUtc.AddHours(1),
            summary: className);

        var icsAttachment = new Attachment(
            new MemoryStream(icsBytes),
            "soul-pilates-cancellation.ics",
            "text/calendar");

        await SendEmailAsync(toEmail, subject, body, icsAttachment);
    }

    public async Task SendClassReminderAsync(string toEmail, string clientName, string bookingReference,
        string className, string instructorName, DateTime classTime, string format,
        DateTime? endTime, string reminderWindow)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(toEmail)) return;
        if (!await IsTemplateEnabledAsync(EmailTemplateIds.ClassReminder)) return;

        // Window-specific subject + heading copy. The two windows
        // share a body shape; the only divergence is the lead phrase
        // and the "arrival" copy.
        var is1h = reminderWindow == "1h";
        var reminderSubject = is1h
            ? $"Class starts in 1 hour — {className} | Lớp bắt đầu sau 1 giờ — Soul Pilates"
            : $"Tomorrow at the studio — {className} | Lớp ngày mai — Soul Pilates";
        var heading = is1h ? "Class starts in 1 hour ⏰" : "See you tomorrow ✨";
        var subtitleVi = is1h ? "Lớp bắt đầu sau 1 giờ" : "Hẹn gặp lại ngày mai";
        var arrivalCopy = is1h
            ? "Heading to the studio? Please arrive 10 minutes early so we can settle you in."
            : "Tomorrow's class is locked in. Please arrive 10 minutes early.";
        var arrivalCopyVi = is1h
            ? "Đang trên đường đến studio? Vui lòng đến trước 10 phút."
            : "Lớp ngày mai đã được xác nhận. Vui lòng đến trước 10 phút.";

        var startUtc = DateTime.SpecifyKind(classTime, DateTimeKind.Utc);
        var endUtc = endTime.HasValue
            ? DateTime.SpecifyKind(endTime.Value, DateTimeKind.Utc)
            : startUtc.AddHours(1);

        var dateStr = StudioLocal(classTime).ToString("dddd, dd MMM yyyy");
        var timeStr = StudioLocal(classTime).ToString("hh:mm tt");

        var safeClient = EmailTemplateHelper.EncodeText(clientName);
        var safeRef = EmailTemplateHelper.EncodeText(bookingReference);
        var safeClass = EmailTemplateHelper.EncodeText(className);
        var safeFormat = EmailTemplateHelper.EncodeText(format);
        var safeInstructor = EmailTemplateHelper.EncodeText(instructorName);

        // SPM-76 — substitution. ArrivalCopy / ReminderSubject carry the
        // window-specific (1h vs 24h) copy; the heading/subtitle stay code-side.
        var bodyValues = new Dictionary<string, string>
        {
            ["ClientName"] = safeClient,
            ["BookingReference"] = safeRef,
            ["ClassName"] = safeClass,
            ["Format"] = safeFormat,
            ["Date"] = dateStr,
            ["Time"] = timeStr,
            ["Instructor"] = safeInstructor,
            ["ArrivalCopy"] = arrivalCopy,
            ["ArrivalCopyVi"] = arrivalCopyVi,
        };
        var subjectValues = new Dictionary<string, string> { ["ReminderSubject"] = reminderSubject };

        var (subject, inner) = await ResolveTemplateAsync(
            EmailTemplateIds.ClassReminder,
            defaultSubject: "{ReminderSubject}",
            defaultBody: EmailTemplateDefaults.ClassReminderBody,
            subjectValues: subjectValues,
            bodyValues: bodyValues);

        var body = EmailTemplateHelper.Layout(
            heading: heading,
            subtitleVi: subtitleVi,
            innerHtml: inner);

        // Reuse the original booking UID so a client's calendar app
        // sees this as a refresh of the existing event, not a new one.
        // SEQUENCE remains 0 — matches the original invite, no bump.
        var icsBytes = IcsCalendarBuilder.BuildEventInvite(
            uid: $"{bookingReference}@soulpilates.com.vn",
            startUtc: startUtc,
            endUtc: endUtc,
            summary: $"{className} — {instructorName}",
            description: $"Soul Pilates Da Nang · {format} · Reference {bookingReference}",
            location: EmailTemplateHelper.StudioLocation);

        var icsAttachment = new Attachment(
            new MemoryStream(icsBytes),
            $"soul-pilates-{bookingReference}.ics",
            "text/calendar");

        await SendEmailAsync(toEmail, subject, body, icsAttachment);
    }

    public async Task SendVerificationEmailAsync(string toEmail, string fullName, string token)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(toEmail)) return;

        var verifyUrl = $"{_publicBaseUrl}/verify-email?token={token}";

        var safeName = EmailTemplateHelper.EncodeText(fullName);

        // SPM-76 — {VerifyUrl} is the code-built deep-link (required variable).
        var bodyValues = new Dictionary<string, string>
        {
            ["FullName"] = safeName,
            ["VerifyUrl"] = verifyUrl,
        };

        var (subject, inner) = await ResolveTemplateAsync(
            EmailTemplateIds.Verification,
            defaultSubject: "Verify your Soul Pilates account | Xác minh tài khoản",
            defaultBody: EmailTemplateDefaults.VerificationBody,
            subjectValues: new Dictionary<string, string>(),
            bodyValues: bodyValues);

        var body = EmailTemplateHelper.Layout(
            heading: "Verify your email",
            subtitleVi: "Xác minh địa chỉ email của bạn",
            innerHtml: inner);

        await SendEmailAsync(toEmail, subject, body);
    }

    /// <summary>
    /// Send the password-reset deep-link to a customer who hit the
    /// <c>/forgot-password</c> page. Mirrors the verify-email contract:
    /// <list type="bullet">
    ///   <item>Silently no-ops when SMTP is disabled or recipient blank.</item>
    ///   <item>Link target uses <see cref="_publicBaseUrl"/> so dev, staging and prod all land on the right host.</item>
    ///   <item>Token is treated as opaque — the service has already persisted the hash + expiry; we only render it.</item>
    /// </list>
    /// The reset link expires in 24h to match the entity's
    /// <see cref="CustomerAccount.PasswordResetExpiry"/> contract.
    /// </summary>
    public async Task SendPasswordResetEmailAsync(string toEmail, string fullName, string token)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(toEmail)) return;

        var resetUrl = $"{_publicBaseUrl}/reset-password?token={token}";

        var safeName = EmailTemplateHelper.EncodeText(fullName);

        // SPM-76 — {ResetUrl} is the code-built deep-link (required variable so an
        // admin edit can never strip the reset link out of the email).
        var bodyValues = new Dictionary<string, string>
        {
            ["FullName"] = safeName,
            ["ResetUrl"] = resetUrl,
        };

        var (subject, inner) = await ResolveTemplateAsync(
            EmailTemplateIds.PasswordReset,
            defaultSubject: "Reset your Soul Pilates password | Đặt lại mật khẩu",
            defaultBody: EmailTemplateDefaults.PasswordResetBody,
            subjectValues: new Dictionary<string, string>(),
            bodyValues: bodyValues);

        var body = EmailTemplateHelper.Layout(
            heading: "Reset your password",
            subtitleVi: "Đặt lại mật khẩu của bạn",
            innerHtml: inner);

        await SendEmailAsync(toEmail, subject, body);
    }

    // Migration activation — invites an existing client to activate their new
    // portal account by setting a password. Reuses the reset-password page
    // (with ?activate=1 so the page shows activation copy). 30-day link.
    public async Task SendActivationEmailAsync(string toEmail, string fullName, string token)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(toEmail)) return;

        var activateUrl = $"{_publicBaseUrl}/reset-password?token={token}&activate=1";
        var safeName = EmailTemplateHelper.EncodeText(fullName);

        var inner = $@"<p>Hi {safeName},</p>
<p>We've <strong>upgraded to a brand-new, better booking system</strong> &mdash; and we're so excited to share it with you. We've already set up your account with your existing details; just choose a password to activate it.</p>
<p>Once you're in, you can now <strong>see all of your package credits in real time</strong>, book classes online in seconds, and view your full booking history &mdash; all in one place.</p>
<p style=""text-align:center;margin:28px 0;""><a href=""{activateUrl}"" style=""background:#EA6A24;color:#ffffff;padding:14px 30px;border-radius:8px;text-decoration:none;font-weight:600;display:inline-block;font-family:Arial,sans-serif;"">Activate my account</a></p>
<p style=""font-size:13px;color:#777777;"">Or paste this link into your browser:<br><a href=""{activateUrl}"" style=""color:#EA6A24;"">{activateUrl}</a></p>
<p style=""font-size:13px;color:#777777;"">This link is valid for 30 days. If you weren't expecting this, you can safely ignore this email.</p>";

        var body = EmailTemplateHelper.Layout(
            heading: "Activate your account",
            subtitleVi: "Kích hoạt tài khoản của bạn",
            innerHtml: inner);

        await SendEmailAsync(toEmail, "Activate your Soul Pilates account | Kích hoạt tài khoản", body);
    }

    // Studio Google review page — surfaced in the post-first-class review request.
    private const string GoogleReviewUrl = "https://share.google/GXuGXXVZ3RIcQJ2KK";

    public async Task SendReviewRequestAsync(string toEmail, string clientName)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(toEmail)) return;
        if (!await IsTemplateEnabledAsync(EmailTemplateIds.ReviewRequest)) return;

        var safeName = EmailTemplateHelper.EncodeText(clientName);

        var bodyValues = new Dictionary<string, string>
        {
            ["ClientName"] = safeName,
            ["ReviewUrl"] = GoogleReviewUrl,
        };

        var (subject, inner) = await ResolveTemplateAsync(
            EmailTemplateIds.ReviewRequest,
            defaultSubject: "How was your first class? ⭐ | Trải nghiệm của bạn thế nào?",
            defaultBody: EmailTemplateDefaults.ReviewRequestBody,
            subjectValues: new Dictionary<string, string>(),
            bodyValues: bodyValues);

        var body = EmailTemplateHelper.Layout(
            heading: "How was your first class? ⭐",
            subtitleVi: "Trải nghiệm đầu tiên của bạn",
            innerHtml: inner);

        await SendEmailAsync(toEmail, subject, body);
    }

    public async Task SendBirthdayEmailAsync(string toEmail, string clientName)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(toEmail)) return;
        if (!await IsTemplateEnabledAsync(EmailTemplateIds.Birthday)) return;

        var safeName = EmailTemplateHelper.EncodeText(string.IsNullOrWhiteSpace(clientName) ? "there" : clientName);

        var bodyValues = new Dictionary<string, string>
        {
            ["ClientName"] = safeName,
            ["BookingUrl"] = $"{_publicBaseUrl}/booking",
        };

        var (subject, inner) = await ResolveTemplateAsync(
            EmailTemplateIds.Birthday,
            defaultSubject: "Happy Birthday from Soul Pilates! 🎉 | Chúc mừng sinh nhật",
            defaultBody: EmailTemplateDefaults.BirthdayBody,
            subjectValues: new Dictionary<string, string>(),
            bodyValues: bodyValues);

        var body = EmailTemplateHelper.Layout(
            heading: "Happy Birthday! 🎉",
            subtitleVi: "Chúc mừng sinh nhật",
            innerHtml: inner);

        await SendEmailAsync(toEmail, subject, body);
    }

    public async Task SendVipEmailAsync(string toEmail, string clientName)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(toEmail)) return;
        if (!await IsTemplateEnabledAsync(EmailTemplateIds.VipAchieved)) return;

        var safeName = EmailTemplateHelper.EncodeText(string.IsNullOrWhiteSpace(clientName) ? "there" : clientName);
        var bodyValues = new Dictionary<string, string>
        {
            ["ClientName"] = safeName,
            ["BookingUrl"] = $"{_publicBaseUrl}/booking",
        };

        var (subject, inner) = await ResolveTemplateAsync(
            EmailTemplateIds.VipAchieved,
            defaultSubject: "You're now a Soul Pilates VIP 👑 | Bạn đã trở thành VIP",
            defaultBody: EmailTemplateDefaults.VipAchievedBody,
            subjectValues: new Dictionary<string, string>(),
            bodyValues: bodyValues);

        var body = EmailTemplateHelper.Layout(
            heading: "You're a VIP! 👑",
            subtitleVi: "Bạn đã trở thành VIP",
            innerHtml: inner);

        await SendEmailAsync(toEmail, subject, body);
    }

    public async Task SendSuperVipEmailAsync(string toEmail, string clientName)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(toEmail)) return;
        if (!await IsTemplateEnabledAsync(EmailTemplateIds.SuperVipAchieved)) return;

        var safeName = EmailTemplateHelper.EncodeText(string.IsNullOrWhiteSpace(clientName) ? "there" : clientName);
        var bodyValues = new Dictionary<string, string>
        {
            ["ClientName"] = safeName,
            ["BookingUrl"] = $"{_publicBaseUrl}/booking",
        };

        var (subject, inner) = await ResolveTemplateAsync(
            EmailTemplateIds.SuperVipAchieved,
            defaultSubject: "You've reached Super VIP 💎 | Bạn đã đạt Super VIP",
            defaultBody: EmailTemplateDefaults.SuperVipAchievedBody,
            subjectValues: new Dictionary<string, string>(),
            bodyValues: bodyValues);

        var body = EmailTemplateHelper.Layout(
            heading: "Super VIP 💎",
            subtitleVi: "Bạn đã đạt Super VIP",
            innerHtml: inner);

        await SendEmailAsync(toEmail, subject, body);
    }

    public async Task SendReceiptAsync(string toEmail, string clientName, InvoiceReceiptModel receipt, byte[] pdfBytes)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(toEmail) || pdfBytes is null || pdfBytes.Length == 0) return;
        if (!await IsTemplateEnabledAsync(EmailTemplateIds.Receipt)) return;

        var vn = CultureInfo.GetCultureInfo("vi-VN");
        var receiptNumber = string.IsNullOrWhiteSpace(receipt.InvoiceNumber) ? "—" : receipt.InvoiceNumber;
        var totalNet = string.Format(vn, "{0:N0} {1}", Math.Round(receipt.TotalNet, 0, MidpointRounding.AwayFromZero), receipt.CurrencySymbol);
        var amountReceived = string.Format(vn, "{0:N0} {1}", Math.Round(receipt.AmountReceived, 0, MidpointRounding.AwayFromZero), receipt.CurrencySymbol);
        var owedLine = receipt.AmountOwed > 0
            ? $"<tr><td style='padding: 7px 0; color: #C44B4B; border-top: 1px solid #E8E5E0;'>Balance owed / Còn nợ</td><td style='padding: 7px 0; text-align: right; font-weight: 700; color: #C44B4B; border-top: 1px solid #E8E5E0;'>{string.Format(vn, "{0:N0} {1}", Math.Round(receipt.AmountOwed, 0, MidpointRounding.AwayFromZero), receipt.CurrencySymbol)}</td></tr>"
            : string.Empty;
        var dateStr = receipt.IssueDate.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);

        var safeClient = EmailTemplateHelper.EncodeText(clientName);
        var safeReceiptNumber = EmailTemplateHelper.EncodeText(receiptNumber);

        // SPM-76 — {OwedLine} is the optional balance-owed <tr> fragment (already
        // code-built HTML, empty when nothing is owed). {AccountUrl} is the portal
        // CTA. Subject uses the RAW receipt number, matching legacy output.
        var bodyValues = new Dictionary<string, string>
        {
            ["ClientName"] = safeClient,
            ["ReceiptNumber"] = safeReceiptNumber,
            ["Date"] = dateStr,
            ["TotalNet"] = totalNet,
            ["AmountReceived"] = amountReceived,
            ["OwedLine"] = owedLine,
            ["AccountUrl"] = CustomerPortalUrl,
        };
        var subjectValues = new Dictionary<string, string> { ["ReceiptNumber"] = receiptNumber };

        var (subject, inner) = await ResolveTemplateAsync(
            EmailTemplateIds.Receipt,
            defaultSubject: "Receipt {ReceiptNumber} — Soul Pilates | Biên nhận thanh toán",
            defaultBody: EmailTemplateDefaults.ReceiptBody,
            subjectValues: subjectValues,
            bodyValues: bodyValues);

        var body = EmailTemplateHelper.Layout(
            heading: "Thank you for your purchase ✓",
            subtitleVi: "Cảm ơn bạn đã mua hàng!",
            innerHtml: inner);

        var pdfAttachment = new Attachment(
            new MemoryStream(pdfBytes),
            $"receipt-{receiptNumber}.pdf",
            MediaTypeNames.Application.Pdf);

        await SendEmailAsync(toEmail, subject, body, pdfAttachment);
    }

    // P4-S02 — Waitlist promotion notification
    public async Task SendWaitlistPromotedAsync(string toEmail, string clientName, string bookingReference,
        string className, string instructorName, DateTime classTime, string format,
        DateTime? endTime)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(toEmail)) return;
        if (!await IsTemplateEnabledAsync(EmailTemplateIds.WaitlistPromoted)) return;

        var startUtc = DateTime.SpecifyKind(classTime, DateTimeKind.Utc);
        var endUtc = endTime.HasValue
            ? DateTime.SpecifyKind(endTime.Value, DateTimeKind.Utc)
            : startUtc.AddHours(1);

        var dateStr = StudioLocal(classTime).ToString("dddd, dd MMM yyyy");
        var timeStr = StudioLocal(classTime).ToString("hh:mm tt");

        var safeClient = EmailTemplateHelper.EncodeText(clientName);
        var safeRef = EmailTemplateHelper.EncodeText(bookingReference);
        var safeClass = EmailTemplateHelper.EncodeText(className);
        var safeFormat = EmailTemplateHelper.EncodeText(format);
        var safeInstructor = EmailTemplateHelper.EncodeText(instructorName);

        // SPM-76 — substitution. {AccountUrl} is the portal CTA. Subject uses the
        // RAW class name, matching legacy output.
        var bodyValues = new Dictionary<string, string>
        {
            ["ClientName"] = safeClient,
            ["BookingReference"] = safeRef,
            ["ClassName"] = safeClass,
            ["Format"] = safeFormat,
            ["Date"] = dateStr,
            ["Time"] = timeStr,
            ["Instructor"] = safeInstructor,
            ["AccountUrl"] = CustomerPortalUrl,
        };
        var subjectValues = new Dictionary<string, string> { ["ClassName"] = className };

        var (subject, inner) = await ResolveTemplateAsync(
            EmailTemplateIds.WaitlistPromoted,
            defaultSubject: "You're in! A spot opened for {ClassName} | Bạn đã có chỗ — Soul Pilates",
            defaultBody: EmailTemplateDefaults.WaitlistPromotedBody,
            subjectValues: subjectValues,
            bodyValues: bodyValues);

        var body = EmailTemplateHelper.Layout(
            heading: "You're in! ✨",
            subtitleVi: "Đã có chỗ — bạn được chuyển từ danh sách chờ",
            innerHtml: inner);

        // Build the .ics calendar invite. UID format matches the regular
        // booking-confirmation flow so calendar clients reconcile by UID
        // if the customer later cancels.
        var icsBytes = IcsCalendarBuilder.BuildEventInvite(
            uid: $"{bookingReference}@soulpilates.com.vn",
            startUtc: startUtc,
            endUtc: endUtc,
            summary: $"{className} — {instructorName}",
            description: $"Soul Pilates Da Nang · {format} · Reference {bookingReference} · Promoted from waitlist",
            location: EmailTemplateHelper.StudioLocation);

        var icsAttachment = new Attachment(
            new MemoryStream(icsBytes),
            $"soul-pilates-{bookingReference}.ics",
            "text/calendar");

        await SendEmailAsync(toEmail, subject, body, icsAttachment);
    }

    public async Task SendGenericAsync(string toEmail, string subject, string heading, string bodyText,
        string? ctaUrl = null, string? ctaLabel = null)
    {
        if (!_enabled || string.IsNullOrWhiteSpace(toEmail)) return;

        // Build the CTA button only when a URL is supplied. The default
        // label matches the in-app branding ("Open in Soul Pilates") so
        // recipients can tell the email is from the CRM, not a marketing
        // blast.
        var ctaHtml = string.IsNullOrWhiteSpace(ctaUrl)
            ? string.Empty
            : $@"
  <div style='text-align:center; margin: 24px 0 8px;'>
    <a href='{ctaUrl}' style='display:inline-block; padding:13px 28px; background:#EA6A24; color:#fff; text-decoration:none; border-radius:10px; font-size:14px; font-weight:700;'>{EmailTemplateHelper.EncodeText(ctaLabel ?? "Open in Soul Pilates")}</a>
  </div>";

        // SPM-76 — {BodyText} is the caller's one-line message (HTML-encoded);
        // {CtaHtml} is the optional code-built button fragment. The subject token
        // {Subject} carries the caller's bare subject line verbatim.
        // Order matters: substitute the structural {CtaHtml} token BEFORE the
        // user-content {BodyText} so a recipient-supplied literal "{CtaHtml}" in
        // the body text can't be re-interpreted as the button on a second pass.
        var bodyValues = new Dictionary<string, string>
        {
            ["CtaHtml"] = ctaHtml,
            ["BodyText"] = EmailTemplateHelper.EncodeText(bodyText),
        };
        var subjectValues = new Dictionary<string, string> { ["Subject"] = subject };

        var (resolvedSubject, inner) = await ResolveTemplateAsync(
            EmailTemplateIds.Generic,
            defaultSubject: "{Subject}",
            defaultBody: EmailTemplateDefaults.GenericBody,
            subjectValues: subjectValues,
            bodyValues: bodyValues);

        var body = EmailTemplateHelper.Layout(
            heading: heading,
            subtitleVi: "Thông báo từ Soul Pilates",
            innerHtml: inner,
            footerNote: "You're receiving this because push notifications missed your device. Adjust your preferences in Settings → Notifications.");

        await SendEmailAsync(toEmail, resolvedSubject, body);
    }

    /// <summary>
    /// SPM-76 — Resolve an editable template's raw (pre-substitution) subject +
    /// inner body for <paramref name="templateId"/>, then substitute into each.
    /// Returns the rendered (subject, innerHtml) pair.
    ///
    /// <para>
    /// The subject and body are substituted from SEPARATE dictionaries on purpose:
    /// the body is HTML (user-supplied fields must be HTML-encoded), whereas the
    /// subject is plain text (encoding it would render visible <c>&amp;amp;</c>
    /// noise). Callers pass encoded values in <paramref name="bodyValues"/> and the
    /// raw equivalents in <paramref name="subjectValues"/>, preserving the exact
    /// legacy behaviour where the subject used the un-encoded class/receipt name.
    /// </para>
    ///
    /// <para>
    /// SAFE-FALLBACK: the stored override is only used when the settings service
    /// resolves successfully; the resolver itself already fills any blank field
    /// with the built-in default. If the service is unavailable, throws, or
    /// returns null (unknown id), we fall back to the
    /// <paramref name="defaultSubject"/> / <paramref name="defaultBody"/> passed
    /// in by the caller — the legacy hardcoded strings — so an email can never
    /// go out blank.
    /// </para>
    /// </summary>
    private async Task<bool> IsTemplateEnabledAsync(string templateId)
    {
        if (_settingsService == null) return true;
        try
        {
            var resolved = await _settingsService.GetResolvedEmailTemplateAsync(templateId);
            return resolved == null || resolved.IsEnabled;
        }
        catch { return true; }
    }

    private async Task<(string subject, string innerHtml)> ResolveTemplateAsync(
        string templateId,
        string defaultSubject,
        string defaultBody,
        IReadOnlyDictionary<string, string> subjectValues,
        IReadOnlyDictionary<string, string> bodyValues)
    {
        var rawSubject = defaultSubject;
        var rawBody = defaultBody;

        if (_settingsService != null)
        {
            try
            {
                var resolved = await _settingsService.GetResolvedEmailTemplateAsync(templateId);
                if (resolved != null)
                {
                    if (!string.IsNullOrWhiteSpace(resolved.Subject)) rawSubject = resolved.Subject;
                    if (!string.IsNullOrWhiteSpace(resolved.BodyHtml)) rawBody = resolved.BodyHtml;
                }
            }
            catch
            {
                // Email is fire-and-forget — never let a settings hiccup break a
                // send. Fall through to the hardcoded defaults.
            }
        }

        return (
            EmailTemplateHelper.Render(rawSubject, subjectValues),
            EmailTemplateHelper.Render(rawBody, bodyValues));
    }

    private async Task SendEmailAsync(string to, string subject, string htmlBody)
        => await SendEmailAsync(to, subject, htmlBody, attachment: null);

    private async Task SendEmailAsync(string to, string subject, string htmlBody, Attachment? attachment)
    {
        // ── Test-mode guard ──
        // With SmtpSettings:TestMode=true, real customers never get test mail.
        // The recipient is either exempted (TestAllowlist), redirected to a single
        // test inbox (TestRedirectTo) with the intended recipient shown in the
        // subject, or dropped entirely if no redirect target is configured.
        // Preserve the true intended recipient for the audit log even when test-mode
        // rewrites `to`/`subject` below.
        var intendedTo = to ?? string.Empty;
        string? redirectedTo = null;

        if (_testMode && !_testAllowlist.Contains((to ?? string.Empty).Trim().ToLowerInvariant()))
        {
            if (string.IsNullOrWhiteSpace(_testRedirectTo))
            {
                _logger.LogInformation("[EmailService] TEST MODE — suppressed email to {To} (subject: {Subject})", to, subject);
                await LogEmailAsync(intendedTo, subject, "SUPPRESSED", null, null, htmlBody);
                return;
            }
            _logger.LogInformation("[EmailService] TEST MODE — redirecting email for {To} → {Redirect}", to, _testRedirectTo);
            subject = $"[TEST → {to}] {subject}";
            redirectedTo = _testRedirectTo;
            to = _testRedirectTo;
        }

        try
        {
            using var client = new SmtpClient(_smtpHost, _smtpPort)
            {
                Credentials = new NetworkCredential(_smtpUser, _smtpPass),
                EnableSsl = true
            };

            using var msg = new MailMessage
            {
                From = new MailAddress(_fromEmail, _fromName),
                Subject = subject,
                Body = htmlBody,
                IsBodyHtml = true
            };
            msg.To.Add(to);

            // Deliverability: a List-Unsubscribe header is a strong positive signal
            // for Gmail/Outlook and reduces spam-foldering. Points to the studio's
            // monitored inbox. Reply-To keeps replies going somewhere a human reads
            // (the From is a no-reply address).
            msg.Headers.Add("List-Unsubscribe", "<mailto:soulpilates.danang@gmail.com?subject=Unsubscribe>");
            msg.ReplyToList.Add(new MailAddress("soulpilates.danang@gmail.com", _fromName));

            if (attachment is not null)
                msg.Attachments.Add(attachment);

            await client.SendMailAsync(msg);
            await LogEmailAsync(intendedTo, subject, redirectedTo == null ? "SENT" : "REDIRECTED", null, redirectedTo, htmlBody);
        }
        catch (Exception ex)
        {
            // SPM-94 / SPM-127: log but don't throw — an email failure must never break
            // booking or POS checkout, but a swallowed SMTP error must still leave a
            // diagnosable trace. Now routed through the structured logger so failures
            // surface in Serilog/GlitchTip. Swallow semantics unchanged: no rethrow.
            _logger.LogError(ex, "[EmailService] Failed to send to {To} (subject: {Subject})", to, subject);
            await LogEmailAsync(intendedTo, subject, "FAILED", ex.Message, redirectedTo, htmlBody);
        }
        finally
        {
            attachment?.Dispose();
        }
    }

    /// <summary>Best-effort write to the in-app email audit log. Swallows all errors.</summary>
    private async Task LogEmailAsync(string to, string subject, string status, string? error, string? redirectedTo, string? htmlBody)
    {
        if (_emailLogService == null) return;
        try
        {
            await _emailLogService.RecordAsync(new EmailLog
            {
                To = to,
                Subject = subject,
                Status = status,
                Error = error,
                RedirectedTo = redirectedTo,
                HtmlBody = htmlBody,
            });
        }
        catch { /* never let audit logging affect a send */ }
    }
}
