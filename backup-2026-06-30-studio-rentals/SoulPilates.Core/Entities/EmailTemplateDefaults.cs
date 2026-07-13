namespace SoulPilates.Core.Entities;

/// <summary>
/// Stable string keys for each editable email template (SPM-76). Kept as
/// constants so the service, the defaults catalogue, and any future caller all
/// reference the same identifiers instead of magic strings.
/// </summary>
public static class EmailTemplateIds
{
    public const string BookingConfirmation = "booking-confirmation";
    public const string ClassCancelled = "class-cancelled";
    public const string ClassReminder = "class-reminder";
    public const string Verification = "verification";
    public const string PasswordReset = "password-reset";
    public const string Receipt = "receipt";
    public const string WaitlistPromoted = "waitlist-promoted";
    public const string Generic = "generic";
}

/// <summary>
/// The built-in default subject + inner-body HTML for every editable email
/// template, plus the variable metadata the admin UI surfaces (SPM-76).
///
/// <para>
/// These bodies are the EXACT strings <c>EmailService</c> produced before the
/// template-editor feature, with the previously-interpolated runtime values
/// swapped for <c>{Token}</c> placeholders. <c>EmailService</c> substitutes the
/// same dictionary of values it used to interpolate, so when a template is left
/// uncustomised the rendered email is byte-for-byte identical to the legacy
/// output. This is the safety net that keeps booking / payment / reset emails
/// from ever breaking.
/// </para>
///
/// <para>
/// IMPORTANT: the inner-body HTML here is the per-template fragment only. The
/// shared chrome (header band, footer, address) is still applied by
/// <c>EmailTemplateHelper.Layout</c> AROUND this fragment at send-time — it is
/// deliberately NOT editable so brand chrome can't be accidentally destroyed.
/// </para>
/// </summary>
public static class EmailTemplateDefaults
{
    /// <summary>
    /// Builds the canonical list of built-in templates. <c>SettingsService</c>
    /// uses this to backfill any template that is missing from the stored
    /// settings document, and to resolve the default subject/body when a stored
    /// template is blank.
    /// </summary>
    public static List<EmailTemplate> All() => new()
    {
        new EmailTemplate
        {
            Id = EmailTemplateIds.BookingConfirmation,
            Name = "Booking Confirmation",
            Subject = "Booking Confirmed — {ClassName} | Xác nhận đặt lịch — Soul Pilates",
            BodyHtml = BookingConfirmationBody,
            RequiredVariables = new() { "ClientName", "BookingReference", "ClassName" },
            AvailableVariables = new() { "ClientName", "BookingReference", "ClassName", "Format", "Date", "Time", "Instructor", "CancelHours" },
        },
        new EmailTemplate
        {
            Id = EmailTemplateIds.ClassCancelled,
            Name = "Class Cancelled",
            Subject = "Class Cancelled — {ClassName} | Lớp học đã bị hủy — Soul Pilates",
            BodyHtml = ClassCancelledBody,
            RequiredVariables = new() { "ClientName", "ClassName" },
            AvailableVariables = new() { "ClientName", "ClassName", "Date", "Time", "BookingUrl" },
        },
        new EmailTemplate
        {
            Id = EmailTemplateIds.ClassReminder,
            Name = "Class Reminder",
            Subject = "{ReminderSubject}",
            BodyHtml = ClassReminderBody,
            RequiredVariables = new() { "ClientName", "BookingReference", "ClassName" },
            AvailableVariables = new() { "ClientName", "BookingReference", "ClassName", "Format", "Date", "Time", "Instructor", "ReminderSubject", "ArrivalCopy", "ArrivalCopyVi" },
        },
        new EmailTemplate
        {
            Id = EmailTemplateIds.Verification,
            Name = "Email Verification",
            Subject = "Verify your Soul Pilates account | Xác minh tài khoản",
            BodyHtml = VerificationBody,
            RequiredVariables = new() { "FullName", "VerifyUrl" },
            AvailableVariables = new() { "FullName", "VerifyUrl" },
        },
        new EmailTemplate
        {
            Id = EmailTemplateIds.PasswordReset,
            Name = "Password Reset",
            Subject = "Reset your Soul Pilates password | Đặt lại mật khẩu",
            BodyHtml = PasswordResetBody,
            RequiredVariables = new() { "FullName", "ResetUrl" },
            AvailableVariables = new() { "FullName", "ResetUrl" },
        },
        new EmailTemplate
        {
            Id = EmailTemplateIds.Receipt,
            Name = "Payment Receipt",
            Subject = "Receipt {ReceiptNumber} — Soul Pilates | Biên nhận thanh toán",
            BodyHtml = ReceiptBody,
            RequiredVariables = new() { "ClientName", "ReceiptNumber" },
            AvailableVariables = new() { "ClientName", "ReceiptNumber", "Date", "TotalNet", "AmountReceived", "OwedLine", "AccountUrl" },
        },
        new EmailTemplate
        {
            Id = EmailTemplateIds.WaitlistPromoted,
            Name = "Waitlist Promoted",
            Subject = "You're in! A spot opened for {ClassName} | Bạn đã có chỗ — Soul Pilates",
            BodyHtml = WaitlistPromotedBody,
            RequiredVariables = new() { "ClientName", "BookingReference", "ClassName" },
            AvailableVariables = new() { "ClientName", "BookingReference", "ClassName", "Format", "Date", "Time", "Instructor", "AccountUrl" },
        },
        new EmailTemplate
        {
            Id = EmailTemplateIds.Generic,
            Name = "Generic Notification",
            Subject = "{Subject}",
            BodyHtml = GenericBody,
            RequiredVariables = new() { "BodyText" },
            AvailableVariables = new() { "Subject", "BodyText", "CtaHtml" },
        },
    };

    /// <summary>Look up a single built-in default by id, or null if unknown.</summary>
    public static EmailTemplate? ById(string id) =>
        All().FirstOrDefault(t => t.Id == id);

    // ── Body fragments ──────────────────────────────────────────────────────
    // These are verbatim copies of the inner HTML each EmailService method built,
    // with runtime-interpolated values replaced by {Token} placeholders. Keep the
    // whitespace/markup identical to the originals so uncustomised output is
    // unchanged.

    public const string BookingConfirmationBody = @"
      <p style='font-size: 14px; margin: 0 0 20px;'>Hi <strong>{ClientName}</strong>,</p>

      <div style='background: #f6f8fa; border-radius: 8px; padding: 16px 20px; margin-bottom: 20px;'>
        <table style='width: 100%; font-size: 13px; border-collapse: collapse;'>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Reference / Mã đặt</td><td style='padding: 6px 0; text-align: right; font-weight: 600; font-family: monospace; color: #635bff;'>{BookingReference}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Class / Lớp</td><td style='padding: 6px 0; text-align: right; font-weight: 600;'>{ClassName}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Format / Loại</td><td style='padding: 6px 0; text-align: right;'>{Format}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Date / Ngày</td><td style='padding: 6px 0; text-align: right;'>{Date}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Time / Giờ</td><td style='padding: 6px 0; text-align: right;'>{Time}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Instructor / HLV</td><td style='padding: 6px 0; text-align: right;'>{Instructor}</td></tr>
        </table>
      </div>

      <p style='font-size: 13px; color: #4f566b; line-height: 1.6;'>
        Please arrive 10 minutes before class. If you need to cancel, contact us at least {CancelHours} hour(s) in advance.
        <br/><br/>
        Vui lòng đến trước giờ học 10 phút. Nếu cần hủy, vui lòng liên hệ trước ít nhất {CancelHours} giờ.
      </p>

      <!-- ── Grip-socks notice ── -->
      <div style='background: #fdf7f2; border: 1px solid #f0ddd0; border-left: 3px solid #C97B4B; border-radius: 8px; padding: 14px 18px; margin: 20px 0; display: flex; align-items: flex-start; gap: 12px;'>
        <span style='font-size: 22px; line-height: 1; flex-shrink: 0;'>🧦</span>
        <div>
          <p style='margin: 0 0 4px; font-size: 13px; font-weight: 700; color: #7a4f2d;'>Grip Socks Are Required / Cần có tất chống trượt</p>
          <p style='margin: 0; font-size: 12px; color: #9b6a4f; line-height: 1.55;'>
            Complimentary grip socks are provided at the studio, or feel free to bring your own.
            <br/>Tất chống trượt miễn phí được cung cấp tại studio, hoặc bạn có thể mang theo.
          </p>
        </div>
      </div>

      <p style='font-size: 12px; color: #8792a2; margin-top: 12px;'>
        📅 A calendar invite is attached so you can one-tap add this class to your phone.
      </p>";

    public const string ClassCancelledBody = @"
      <p style='font-size: 14px;'>Hi <strong>{ClientName}</strong>,</p>
      <p style='font-size: 13px; color: #4f566b; line-height: 1.6;'>
        We're sorry, the <strong>{ClassName}</strong> class scheduled for <strong>{Date}</strong> at <strong>{Time}</strong> has been cancelled.
        If you had an active package, your credit has been automatically refunded.
        <br/><br/>
        Chúng tôi xin lỗi, lớp <strong>{ClassName}</strong> vào ngày <strong>{Date}</strong> lúc <strong>{Time}</strong> đã bị hủy.
        Nếu bạn có gói tập, credit đã được hoàn lại tự động.
      </p>
      <p style='font-size: 13px; color: #4f566b;'>Please rebook at <a href='{BookingUrl}' style='color: #635bff;'>our booking page</a></p>
      <p style='font-size: 12px; color: #8792a2; margin-top: 12px;'>
        📅 The cancellation is attached as a calendar update — your calendar app will automatically remove this event.
      </p>";

    public const string ClassReminderBody = @"
      <p style='font-size: 14px; margin: 0 0 20px;'>Hi <strong>{ClientName}</strong>,</p>

      <div style='background: #f6f8fa; border-radius: 8px; padding: 16px 20px; margin-bottom: 20px;'>
        <table style='width: 100%; font-size: 13px; border-collapse: collapse;'>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Reference / Mã đặt</td><td style='padding: 6px 0; text-align: right; font-weight: 600; font-family: monospace; color: #635bff;'>{BookingReference}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Class / Lớp</td><td style='padding: 6px 0; text-align: right; font-weight: 600;'>{ClassName}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Format / Loại</td><td style='padding: 6px 0; text-align: right;'>{Format}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Date / Ngày</td><td style='padding: 6px 0; text-align: right;'>{Date}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Time / Giờ</td><td style='padding: 6px 0; text-align: right;'>{Time}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Instructor / HLV</td><td style='padding: 6px 0; text-align: right;'>{Instructor}</td></tr>
        </table>
      </div>

      <p style='font-size: 13px; color: #4f566b; line-height: 1.6;'>
        {ArrivalCopy}
        <br/><br/>
        {ArrivalCopyVi}
      </p>

      <!-- ── Grip-socks notice ── -->
      <div style='background: #fdf7f2; border: 1px solid #f0ddd0; border-left: 3px solid #C97B4B; border-radius: 8px; padding: 14px 18px; margin: 20px 0; display: flex; align-items: flex-start; gap: 12px;'>
        <span style='font-size: 22px; line-height: 1; flex-shrink: 0;'>🧦</span>
        <div>
          <p style='margin: 0 0 4px; font-size: 13px; font-weight: 700; color: #7a4f2d;'>Don't forget your grip socks! / Đừng quên tất chống trượt!</p>
          <p style='margin: 0; font-size: 12px; color: #9b6a4f; line-height: 1.55;'>
            Complimentary grip socks are provided at the studio, or bring your own.
            <br/>Tất chống trượt miễn phí được cung cấp tại studio, hoặc bạn có thể mang theo.
          </p>
        </div>
      </div>

      <p style='font-size: 12px; color: #8792a2; margin-top: 12px;'>
        📅 The calendar entry from your booking is attached so you can re-confirm in one tap if needed.
      </p>";

    public const string VerificationBody = @"
      <p style='font-size: 14px;'>Hi <strong>{FullName}</strong>,</p>
      <p style='font-size: 13px; color: #4f566b; line-height: 1.6;'>
        Click the button below to verify your email and activate your account.<br/>
        Nhấn nút bên dưới để xác minh email và kích hoạt tài khoản của bạn.
      </p>
      <div style='text-align:center; margin: 28px 0;'>
        <a href='{VerifyUrl}' style='background:#635bff;color:white;padding:13px 28px;border-radius:8px;text-decoration:none;font-weight:600;font-size:14px;'>Verify Email / Xác Minh</a>
      </div>
      <p style='font-size: 11px; color: #8792a2;'>This link expires in 24 hours. / Liên kết hết hạn sau 24 giờ.</p>";

    public const string PasswordResetBody = @"
      <p style='font-size: 14px;'>Hi <strong>{FullName}</strong>,</p>
      <p style='font-size: 13px; color: #4f566b; line-height: 1.6;'>
        We received a request to reset the password on your Soul Pilates account.
        Click the button below to choose a new one. If you didn't make this request,
        you can safely ignore this email — your password won't change.<br/><br/>
        Chúng tôi nhận được yêu cầu đặt lại mật khẩu cho tài khoản Soul Pilates của bạn.
        Nhấn nút bên dưới để chọn mật khẩu mới. Nếu bạn không yêu cầu, vui lòng bỏ qua email này.
      </p>
      <div style='text-align:center; margin: 28px 0;'>
        <a href='{ResetUrl}' style='background:#C97B4B;color:white;padding:13px 28px;border-radius:8px;text-decoration:none;font-weight:600;font-size:14px;'>Reset Password / Đặt Lại Mật Khẩu</a>
      </div>
      <p style='font-size: 11px; color: #8792a2; text-align:center;'>This link expires in 24 hours. / Liên kết hết hạn sau 24 giờ.</p>
      <p style='font-size: 11px; color: #8792a2; text-align:center; margin-top: 4px;'>For your security, the link can only be used once.</p>";

    public const string ReceiptBody = @"
      <p style='font-size: 14px; margin: 0 0 20px;'>Hi <strong>{ClientName}</strong>,</p>
      <p style='font-size: 13px; color: #4f566b; line-height: 1.6; margin: 0 0 20px;'>
        Your receipt is attached as a PDF. A summary is below for quick reference.<br/>
        Biên nhận của bạn được đính kèm dưới dạng PDF. Tóm tắt bên dưới.
      </p>

      <div style='background: #f6f8fa; border-radius: 8px; padding: 16px 20px; margin-bottom: 20px;'>
        <table style='width: 100%; font-size: 13px; border-collapse: collapse;'>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Receipt # / Số biên nhận</td><td style='padding: 6px 0; text-align: right; font-weight: 600; font-family: monospace; color: #C97B4B;'>{ReceiptNumber}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Date / Ngày</td><td style='padding: 6px 0; text-align: right;'>{Date}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Total / Tổng</td><td style='padding: 6px 0; text-align: right; font-weight: 600;'>{TotalNet}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Received / Đã nhận</td><td style='padding: 6px 0; text-align: right; font-weight: 600; color: #0e9f6e;'>{AmountReceived}</td></tr>
          {OwedLine}
        </table>
      </div>

      <p style='font-size: 13px; color: #4f566b; line-height: 1.6;'>
        Keep this email for your records. We're delighted to have you in the studio.<br/>
        Vui lòng lưu email này làm chứng từ. Rất vui khi bạn có mặt ở studio.
      </p>

      <!-- P3-S07: CTA button (Q3-S07-2 = A, hardcoded URL matches verification-email precedent). -->
      <div style='text-align:center; margin: 28px 0 4px;'>
        <a href='{AccountUrl}' style='background:#635bff;color:white;padding:13px 28px;border-radius:8px;text-decoration:none;font-weight:600;font-size:14px;'>View your account / Xem tài khoản</a>
      </div>
      <p style='text-align:center; font-size: 11px; color: #8792a2; margin: 0 0 12px;'>See your bookings, packages, and history.</p>";

    public const string WaitlistPromotedBody = @"
      <p style='font-size: 14px; margin: 0 0 16px;'>Hi <strong>{ClientName}</strong>,</p>

      <p style='font-size: 14px; color: #0e9f6e; font-weight: 600; margin: 0 0 12px;'>
        Great news — a spot just opened up on <strong>{ClassName}</strong> and we've promoted you from the waitlist.
      </p>
      <p style='font-size: 13px; color: #4f566b; margin: 0 0 20px;'>
        Tin vui — đã có một chỗ trống trong lớp <strong>{ClassName}</strong> và bạn được chuyển từ danh sách chờ.
      </p>

      <div style='background: #f6f8fa; border-radius: 8px; padding: 16px 20px; margin-bottom: 20px;'>
        <table style='width: 100%; font-size: 13px; border-collapse: collapse;'>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Reference / Mã đặt</td><td style='padding: 6px 0; text-align: right; font-weight: 600; font-family: monospace; color: #635bff;'>{BookingReference}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Class / Lớp</td><td style='padding: 6px 0; text-align: right; font-weight: 600;'>{ClassName}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Format / Loại</td><td style='padding: 6px 0; text-align: right;'>{Format}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Date / Ngày</td><td style='padding: 6px 0; text-align: right;'>{Date}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Time / Giờ</td><td style='padding: 6px 0; text-align: right;'>{Time}</td></tr>
          <tr><td style='padding: 6px 0; color: #8792a2;'>Instructor / HLV</td><td style='padding: 6px 0; text-align: right;'>{Instructor}</td></tr>
        </table>
      </div>

      <p style='font-size: 13px; color: #4f566b; line-height: 1.6;'>
        Your seat is reserved — same as a regular booking. Please arrive 10 minutes before class.
        If you can no longer make it, cancel from <a href='{AccountUrl}' style='color: #635bff;'>My Bookings</a>
        so we can offer the slot to someone else.
        <br/><br/>
        Chỗ của bạn đã được giữ — giống như một đặt lịch thông thường. Vui lòng đến trước 10 phút.
        Nếu không thể tham gia, vui lòng hủy tại <a href='{AccountUrl}' style='color: #635bff;'>Đặt lịch của tôi</a>.
      </p>

      <p style='font-size: 12px; color: #8792a2; margin-top: 12px;'>
        📅 A calendar invite is attached so you can one-tap add this class to your phone.
      </p>";

    public const string GenericBody = @"
  <p style='font-size: 14px; color: #2a2f45; line-height: 1.6; margin: 0;'>
    {BodyText}
  </p>
  {CtaHtml}";
}
