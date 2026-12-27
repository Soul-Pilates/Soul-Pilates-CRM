namespace SoulPilates.Modules.Administration.Contracts;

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
    public const string ClientLaunch = "client-launch";
    public const string ReviewRequest = "review-request";
    public const string Birthday = "birthday";
    public const string VipAchieved = "vip-achieved";
    public const string SuperVipAchieved = "super-vip-achieved";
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
        new EmailTemplate
        {
            Id = EmailTemplateIds.ClientLaunch,
            Name = "App Launch — Welcome to the New System",
            Subject = "Soul Pilates has a brand new system — set up your account today",
            BodyHtml = ClientLaunchBody,
            RequiredVariables = new() { "ClientName", "SetupUrl" },
            AvailableVariables = new() { "ClientName", "SetupUrl" },
        },
        new EmailTemplate
        {
            Id = EmailTemplateIds.ReviewRequest,
            Name = "Review Request (2h after first class)",
            Subject = "How was your first class? ⭐ | Trải nghiệm của bạn thế nào?",
            BodyHtml = ReviewRequestBody,
            RequiredVariables = new() { "ReviewUrl" },
            AvailableVariables = new() { "ClientName", "ReviewUrl" },
        },
        new EmailTemplate
        {
            Id = EmailTemplateIds.Birthday,
            Name = "Birthday Greeting (sent on the client's birthday)",
            Subject = "Happy Birthday from Soul Pilates! 🎉 | Chúc mừng sinh nhật",
            BodyHtml = BirthdayBody,
            RequiredVariables = new() { },
            AvailableVariables = new() { "ClientName", "BookingUrl" },
        },
        new EmailTemplate
        {
            Id = EmailTemplateIds.VipAchieved,
            Name = "VIP Status Reached (sent when a client becomes VIP)",
            Subject = "You're now a Soul Pilates VIP 👑 | Bạn đã trở thành VIP",
            BodyHtml = VipAchievedBody,
            RequiredVariables = new() { },
            AvailableVariables = new() { "ClientName", "BookingUrl" },
        },
        new EmailTemplate
        {
            Id = EmailTemplateIds.SuperVipAchieved,
            Name = "Super VIP Status Reached (sent when a client becomes Super VIP)",
            Subject = "You've reached Super VIP 💎 | Bạn đã đạt Super VIP",
            BodyHtml = SuperVipAchievedBody,
            RequiredVariables = new() { },
            AvailableVariables = new() { "ClientName", "BookingUrl" },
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
      <p style='font-size: 15px; color: #1A1A1A; line-height: 1.6; margin: 0 0 22px;'>
        Hi <strong>{ClientName}</strong>, your spot is confirmed. We can't wait to see you on the mat.
      </p>

      <table role='presentation' width='100%' cellpadding='0' cellspacing='0' style='background: #F5F4F0; border-radius: 14px; margin: 0 0 24px;'>
        <tr><td style='padding: 20px 22px;'>
          <table role='presentation' width='100%' cellpadding='0' cellspacing='0' style='font-size: 13px; border-collapse: collapse;'>
            <tr><td style='padding: 7px 0; color: #9B9B9B;'>Reference / Mã đặt</td><td style='padding: 7px 0; text-align: right; font-weight: 700; font-family: ""SF Mono"", Menlo, monospace; color: #EA6A24; letter-spacing: 0.5px;'>{BookingReference}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Class / Lớp</td><td style='padding: 7px 0; text-align: right; font-weight: 600; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{ClassName}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Format / Loại</td><td style='padding: 7px 0; text-align: right; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{Format}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Date / Ngày</td><td style='padding: 7px 0; text-align: right; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{Date}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Time / Giờ</td><td style='padding: 7px 0; text-align: right; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{Time}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Instructor / HLV</td><td style='padding: 7px 0; text-align: right; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{Instructor}</td></tr>
          </table>
        </td></tr>
      </table>

      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 22px;'>
        Please arrive 10 minutes before class. If you need to cancel, contact us at least {CancelHours} hour(s) in advance.
        <br/><br/>
        Vui lòng đến trước giờ học 10 phút. Nếu cần hủy, vui lòng liên hệ trước ít nhất {CancelHours} giờ.
      </p>

      <!-- ── Directions ── -->
      <div style='text-align:center; margin: 0 0 24px;'>
        <a href='https://maps.app.goo.gl/DKeX1rQVHAMSMy4j7' style='display:inline-block; background:#2C2C2C; color:#ffffff; padding:12px 26px; border-radius:10px; text-decoration:none; font-weight:600; font-size:13px;'>&#9679; Get directions / Chỉ đường đến studio</a>
      </div>

      <!-- ── Grip-socks notice ── -->
      <table role='presentation' width='100%' cellpadding='0' cellspacing='0' style='background: #FDF7F2; border: 1px solid #F0E4DA; border-left: 3px solid #EA6A24; border-radius: 12px; margin: 0 0 20px;'>
        <tr><td style='padding: 16px 20px;'>
          <p style='margin: 0 0 4px; font-size: 13px; font-weight: 700; color: #A85219;'>🧦 Grip Socks Are Required / Cần có tất chống trượt</p>
          <p style='margin: 0; font-size: 12px; color: #B07850; line-height: 1.6;'>
            Complimentary grip socks are provided at the studio, or feel free to bring your own.
            <br/>Tất chống trượt miễn phí được cung cấp tại studio, hoặc bạn có thể mang theo.
          </p>
        </td></tr>
      </table>

      <p style='font-size: 12px; color: #9B9B9B; margin: 0;'>
        📅 A calendar invite is attached so you can one-tap add this class to your phone.
      </p>";

    public const string ClassCancelledBody = @"
      <p style='font-size: 15px; color: #1A1A1A; margin: 0 0 18px;'>Hi <strong>{ClientName}</strong>,</p>

      <table role='presentation' width='100%' cellpadding='0' cellspacing='0' style='background: #FBF0F0; border: 1px solid #F0DADA; border-left: 3px solid #C44B4B; border-radius: 12px; margin: 0 0 20px;'>
        <tr><td style='padding: 16px 20px;'>
          <p style='font-size: 13px; color: #5C5C5C; line-height: 1.7; margin: 0;'>
            We're sorry — the <strong style='color:#1A1A1A;'>{ClassName}</strong> class scheduled for <strong style='color:#1A1A1A;'>{Date}</strong> at <strong style='color:#1A1A1A;'>{Time}</strong> has been cancelled.
            If you had an active package, your credit has been automatically refunded.
            <br/><br/>
            Chúng tôi xin lỗi, lớp <strong style='color:#1A1A1A;'>{ClassName}</strong> vào ngày <strong style='color:#1A1A1A;'>{Date}</strong> lúc <strong style='color:#1A1A1A;'>{Time}</strong> đã bị hủy.
            Nếu bạn có gói tập, credit đã được hoàn lại tự động.
          </p>
        </td></tr>
      </table>

      <div style='text-align:center; margin: 0 0 22px;'>
        <a href='{BookingUrl}' style='display:inline-block; background:#EA6A24; color:#ffffff; padding:13px 30px; border-radius:10px; text-decoration:none; font-weight:700; font-size:14px;'>Find another class / Đặt lớp khác</a>
      </div>

      <p style='font-size: 12px; color: #9B9B9B; margin: 0;'>
        📅 The cancellation is attached as a calendar update — your calendar app will automatically remove this event.
      </p>";

    public const string ClassReminderBody = @"
      <p style='font-size: 15px; color: #1A1A1A; margin: 0 0 22px;'>Hi <strong>{ClientName}</strong>,</p>

      <table role='presentation' width='100%' cellpadding='0' cellspacing='0' style='background: #F5F4F0; border-radius: 14px; margin: 0 0 24px;'>
        <tr><td style='padding: 20px 22px;'>
          <table role='presentation' width='100%' cellpadding='0' cellspacing='0' style='font-size: 13px; border-collapse: collapse;'>
            <tr><td style='padding: 7px 0; color: #9B9B9B;'>Reference / Mã đặt</td><td style='padding: 7px 0; text-align: right; font-weight: 700; font-family: ""SF Mono"", Menlo, monospace; color: #EA6A24; letter-spacing: 0.5px;'>{BookingReference}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Class / Lớp</td><td style='padding: 7px 0; text-align: right; font-weight: 600; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{ClassName}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Format / Loại</td><td style='padding: 7px 0; text-align: right; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{Format}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Date / Ngày</td><td style='padding: 7px 0; text-align: right; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{Date}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Time / Giờ</td><td style='padding: 7px 0; text-align: right; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{Time}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Instructor / HLV</td><td style='padding: 7px 0; text-align: right; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{Instructor}</td></tr>
          </table>
        </td></tr>
      </table>

      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 22px;'>
        {ArrivalCopy}
        <br/><br/>
        {ArrivalCopyVi}
      </p>

      <!-- ── Directions ── -->
      <div style='text-align:center; margin: 0 0 24px;'>
        <a href='https://maps.app.goo.gl/DKeX1rQVHAMSMy4j7' style='display:inline-block; background:#2C2C2C; color:#ffffff; padding:12px 26px; border-radius:10px; text-decoration:none; font-weight:600; font-size:13px;'>&#9679; Get directions / Chỉ đường đến studio</a>
      </div>

      <!-- ── Grip-socks notice ── -->
      <table role='presentation' width='100%' cellpadding='0' cellspacing='0' style='background: #FDF7F2; border: 1px solid #F0E4DA; border-left: 3px solid #EA6A24; border-radius: 12px; margin: 0 0 20px;'>
        <tr><td style='padding: 16px 20px;'>
          <p style='margin: 0 0 4px; font-size: 13px; font-weight: 700; color: #A85219;'>🧦 Don't forget your grip socks! / Đừng quên tất chống trượt!</p>
          <p style='margin: 0; font-size: 12px; color: #B07850; line-height: 1.6;'>
            Complimentary grip socks are provided at the studio, or bring your own.
            <br/>Tất chống trượt miễn phí được cung cấp tại studio, hoặc bạn có thể mang theo.
          </p>
        </td></tr>
      </table>

      <p style='font-size: 12px; color: #9B9B9B; margin: 0;'>
        📅 The calendar entry from your booking is attached so you can re-confirm in one tap if needed.
      </p>";

    public const string VerificationBody = @"
      <p style='font-size: 15px; color: #1A1A1A; margin: 0 0 16px;'>Hi <strong>{FullName}</strong>,</p>
      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 8px;'>
        Welcome! Click the button below to verify your email and activate your account.<br/>
        Nhấn nút bên dưới để xác minh email và kích hoạt tài khoản của bạn.
      </p>
      <div style='text-align:center; margin: 28px 0;'>
        <a href='{VerifyUrl}' style='background:#EA6A24;color:white;padding:14px 32px;border-radius:10px;text-decoration:none;font-weight:700;font-size:14px;display:inline-block;'>Verify Email / Xác Minh</a>
      </div>
      <p style='font-size: 11px; color: #9B9B9B; text-align:center; margin: 0;'>This link expires in 24 hours. / Liên kết hết hạn sau 24 giờ.</p>";

    public const string PasswordResetBody = @"
      <p style='font-size: 15px; color: #1A1A1A; margin: 0 0 16px;'>Hi <strong>{FullName}</strong>,</p>
      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 8px;'>
        We received a request to reset the password on your Soul Pilates account.
        Click the button below to choose a new one. If you didn't make this request,
        you can safely ignore this email — your password won't change.<br/><br/>
        Chúng tôi nhận được yêu cầu đặt lại mật khẩu cho tài khoản Soul Pilates của bạn.
        Nhấn nút bên dưới để chọn mật khẩu mới. Nếu bạn không yêu cầu, vui lòng bỏ qua email này.
      </p>
      <div style='text-align:center; margin: 28px 0;'>
        <a href='{ResetUrl}' style='background:#EA6A24;color:white;padding:14px 32px;border-radius:10px;text-decoration:none;font-weight:700;font-size:14px;display:inline-block;'>Reset Password / Đặt Lại Mật Khẩu</a>
      </div>
      <p style='font-size: 11px; color: #9B9B9B; text-align:center; margin: 0;'>This link expires in 24 hours. / Liên kết hết hạn sau 24 giờ.</p>
      <p style='font-size: 11px; color: #9B9B9B; text-align:center; margin: 4px 0 0;'>For your security, the link can only be used once.</p>";

    public const string ReceiptBody = @"
      <p style='font-size: 15px; color: #1A1A1A; margin: 0 0 18px;'>Hi <strong>{ClientName}</strong>,</p>
      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 22px;'>
        Thank you! Your receipt is attached as a PDF. A summary is below for quick reference.<br/>
        Biên nhận của bạn được đính kèm dưới dạng PDF. Tóm tắt bên dưới.
      </p>

      <table role='presentation' width='100%' cellpadding='0' cellspacing='0' style='background: #F5F4F0; border-radius: 14px; margin: 0 0 24px;'>
        <tr><td style='padding: 20px 22px;'>
          <table role='presentation' width='100%' cellpadding='0' cellspacing='0' style='font-size: 13px; border-collapse: collapse;'>
            <tr><td style='padding: 7px 0; color: #9B9B9B;'>Receipt # / Số biên nhận</td><td style='padding: 7px 0; text-align: right; font-weight: 700; font-family: ""SF Mono"", Menlo, monospace; color: #EA6A24; letter-spacing: 0.5px;'>{ReceiptNumber}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Date / Ngày</td><td style='padding: 7px 0; text-align: right; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{Date}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Total / Tổng</td><td style='padding: 7px 0; text-align: right; font-weight: 600; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{TotalNet}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Received / Đã nhận</td><td style='padding: 7px 0; text-align: right; font-weight: 700; color: #3D8C5C; border-top: 1px solid #E8E5E0;'>{AmountReceived}</td></tr>
            {OwedLine}
          </table>
        </td></tr>
      </table>

      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 6px;'>
        Keep this email for your records. We're delighted to have you in the studio.<br/>
        Vui lòng lưu email này làm chứng từ. Rất vui khi bạn có mặt ở studio.
      </p>

      <div style='text-align:center; margin: 26px 0 6px;'>
        <a href='{AccountUrl}' style='background:#EA6A24;color:white;padding:14px 32px;border-radius:10px;text-decoration:none;font-weight:700;font-size:14px;display:inline-block;'>View your account / Xem tài khoản</a>
      </div>
      <p style='text-align:center; font-size: 11px; color: #9B9B9B; margin: 0;'>See your bookings, packages, and history.</p>";

    public const string WaitlistPromotedBody = @"
      <p style='font-size: 15px; color: #1A1A1A; margin: 0 0 16px;'>Hi <strong>{ClientName}</strong>,</p>

      <table role='presentation' width='100%' cellpadding='0' cellspacing='0' style='background: #EEF6F0; border: 1px solid #D6E8DC; border-left: 3px solid #3D8C5C; border-radius: 12px; margin: 0 0 22px;'>
        <tr><td style='padding: 16px 20px;'>
          <p style='font-size: 14px; color: #2E6B46; font-weight: 700; margin: 0 0 6px;'>
            🎉 Great news — a spot just opened on <strong>{ClassName}</strong> and we've promoted you from the waitlist!
          </p>
          <p style='font-size: 13px; color: #5C5C5C; margin: 0;'>
            Tin vui — đã có một chỗ trống trong lớp <strong style='color:#1A1A1A;'>{ClassName}</strong> và bạn được chuyển từ danh sách chờ.
          </p>
        </td></tr>
      </table>

      <table role='presentation' width='100%' cellpadding='0' cellspacing='0' style='background: #F5F4F0; border-radius: 14px; margin: 0 0 24px;'>
        <tr><td style='padding: 20px 22px;'>
          <table role='presentation' width='100%' cellpadding='0' cellspacing='0' style='font-size: 13px; border-collapse: collapse;'>
            <tr><td style='padding: 7px 0; color: #9B9B9B;'>Reference / Mã đặt</td><td style='padding: 7px 0; text-align: right; font-weight: 700; font-family: ""SF Mono"", Menlo, monospace; color: #EA6A24; letter-spacing: 0.5px;'>{BookingReference}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Class / Lớp</td><td style='padding: 7px 0; text-align: right; font-weight: 600; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{ClassName}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Format / Loại</td><td style='padding: 7px 0; text-align: right; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{Format}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Date / Ngày</td><td style='padding: 7px 0; text-align: right; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{Date}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Time / Giờ</td><td style='padding: 7px 0; text-align: right; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{Time}</td></tr>
            <tr><td style='padding: 7px 0; color: #9B9B9B; border-top: 1px solid #E8E5E0;'>Instructor / HLV</td><td style='padding: 7px 0; text-align: right; color: #1A1A1A; border-top: 1px solid #E8E5E0;'>{Instructor}</td></tr>
          </table>
        </td></tr>
      </table>

      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 22px;'>
        Your seat is reserved — same as a regular booking. Please arrive 10 minutes before class.
        If you can no longer make it, cancel from <a href='{AccountUrl}' style='color: #EA6A24; font-weight: 600;'>My Bookings</a>
        so we can offer the slot to someone else.
        <br/><br/>
        Chỗ của bạn đã được giữ — giống như một đặt lịch thông thường. Vui lòng đến trước 10 phút.
        Nếu không thể tham gia, vui lòng hủy tại <a href='{AccountUrl}' style='color: #EA6A24; font-weight: 600;'>Đặt lịch của tôi</a>.
      </p>

      <p style='font-size: 12px; color: #9B9B9B; margin: 0;'>
        📅 A calendar invite is attached so you can one-tap add this class to your phone.
      </p>";

    public const string GenericBody = @"
  <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0;'>
    {BodyText}
  </p>
  {CtaHtml}";

    public const string ClientLaunchBody = @"
      <p style='font-size: 15px; font-weight: 600; color: #1A1A1A; margin: 0 0 16px;'>Hi {ClientName}, welcome back!</p>

      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 16px;'>
        We've been working long and hard, and we're so excited to finally share this with you —
        <strong>Soul Pilates has launched a brand new system</strong>, and it's better than ever.
      </p>

      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 20px;'>
        Everything you need is now in one place: track your package credits in real time, view and manage your bookings, and stay on top of your wellness journey — all directly through your personal account portal.
      </p>

      <!-- Feature highlights -->
      <div style='background: #fdf7f2; border: 1px solid #f0ddd0; border-radius: 10px; padding: 18px 22px; margin: 0 0 24px;'>
        <p style='font-size: 12px; font-weight: 700; text-transform: uppercase; letter-spacing: 0.06em; color: #EA6A24; margin: 0 0 12px;'>What's new for you</p>
        <ul style='margin: 0; padding: 0; list-style: none; display: grid; gap: 9px;'>
          <li style='font-size: 13px; color: #5C5C5C; display: flex; align-items: baseline; gap: 10px;'>
            <span style='flex-shrink:0; color:#EA6A24; font-size:15px;'>✓</span>
            <span><strong style='color:#1A1A1A;'>Live credit balance</strong> — always see exactly how many sessions you have left</span>
          </li>
          <li style='font-size: 13px; color: #5C5C5C; display: flex; align-items: baseline; gap: 10px;'>
            <span style='flex-shrink:0; color:#EA6A24; font-size:15px;'>✓</span>
            <span><strong style='color:#1A1A1A;'>Book online, anytime</strong> — reserve your spot from your phone without calling</span>
          </li>
          <li style='font-size: 13px; color: #5C5C5C; display: flex; align-items: baseline; gap: 10px;'>
            <span style='flex-shrink:0; color:#EA6A24; font-size:15px;'>✓</span>
            <span><strong style='color:#1A1A1A;'>Full booking history</strong> — every class, every session, all in one place</span>
          </li>
          <li style='font-size: 13px; color: #5C5C5C; display: flex; align-items: baseline; gap: 10px;'>
            <span style='flex-shrink:0; color:#EA6A24; font-size:15px;'>✓</span>
            <span><strong style='color:#1A1A1A;'>Instant receipts</strong> — payment records sent straight to your inbox</span>
          </li>
        </ul>
      </div>

      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 24px;'>
        To get started, set up your password and log in to your new account — it only takes 30 seconds:
      </p>

      <div style='text-align:center; margin: 0 0 28px;'>
        <a href='{SetupUrl}' style='background:#EA6A24;color:white;padding:14px 32px;border-radius:8px;text-decoration:none;font-weight:700;font-size:15px;display:inline-block;letter-spacing:0.01em;'>
          Set Up My Account
        </a>
      </div>

      <p style='font-size: 12px; color: #9B9B9B; text-align:center; margin: 0 0 8px;'>This link expires in 48 hours. If you need a new one, visit the booking page and use &ldquo;Forgot password.&rdquo;</p>

      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 24px 0 0;'>
        Thank you for being part of the Soul Pilates family &mdash; we truly couldn&apos;t have built this without you.
        We can&apos;t wait for you to experience it.
      </p>

      <p style='font-size: 14px; color: #5C5C5C; margin: 12px 0 0;'>With love,<br/><strong style='color:#1A1A1A;'>The Soul Pilates Team</strong></p>";

    public const string ReviewRequestBody = @"
      <p style='font-size: 14px; margin: 0 0 16px;'>Hi <strong>{ClientName}</strong>,</p>

      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 16px;'>
        We hope you loved your first class at Soul Pilates! 💜 Your experience means the world to us,
        and we'd love to hear how it went.
      </p>

      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 20px;'>
        If you have a moment, we'd be so grateful if you could share a quick review on Google —
        it genuinely helps other people in Da Nang discover us.
        <br/><br/>
        Nếu bạn có một chút thời gian, hãy để lại đánh giá trên Google giúp chúng tôi nhé —
        điều đó giúp studio rất nhiều!
      </p>

      <div style='text-align:center; margin: 28px 0;'>
        <a href='{ReviewUrl}' style='background:#EA6A24;color:white;padding:14px 30px;border-radius:8px;text-decoration:none;font-weight:700;font-size:15px;display:inline-block;'>⭐ Leave a Google review</a>
      </div>

      <p style='font-size: 13px; color: #5C5C5C; line-height: 1.7; margin: 16px 0 0;'>
        Thank you for being part of the Soul Pilates family. We can't wait to see you again!
        <br/>Cảm ơn bạn đã đến với Soul Pilates. Hẹn gặp lại bạn!
      </p>";

    public const string BirthdayBody = @"
      <p style='font-size: 15px; color: #1A1A1A; margin: 0 0 18px;'>Happy Birthday, <strong>{ClientName}</strong>! 🎉</p>

      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 18px;'>
        From all of us at Soul Pilates, we're wishing you a wonderful day filled with joy,
        movement, and everything that makes you feel your best. 💜
        <br/><br/>
        Chúc bạn một ngày sinh nhật thật vui, tràn đầy năng lượng và hạnh phúc &mdash; từ đội ngũ Soul Pilates!
      </p>

      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 22px;'>
        Why not treat yourself to a class this week? There's no better way to celebrate you.
        <br/>Hãy tự thưởng cho mình một buổi tập trong tuần này nhé!
      </p>

      <div style='text-align:center; margin: 26px 0;'>
        <a href='{BookingUrl}' style='background:#EA6A24;color:white;padding:14px 30px;border-radius:8px;text-decoration:none;font-weight:700;font-size:15px;display:inline-block;'>🎁 Book your birthday class</a>
      </div>

      <p style='font-size: 13px; color: #5C5C5C; line-height: 1.7; margin: 16px 0 0;'>
        With love,<br/><strong style='color:#1A1A1A;'>The Soul Pilates Team</strong>
      </p>";

    public const string VipAchievedBody = @"
      <p style='font-size: 15px; color: #1A1A1A; margin: 0 0 18px;'>Congratulations, <strong>{ClientName}</strong>! 👑</p>

      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 18px;'>
        You've officially become a <strong>Soul Pilates VIP</strong> &mdash; a heartfelt thank you for
        your dedication to your practice and for being such a valued part of our studio family. 💜
        <br/><br/>
        Bạn đã chính thức trở thành <strong>VIP của Soul Pilates</strong>! Cảm ơn bạn đã luôn đồng hành và
        gắn bó cùng studio của chúng tôi.
      </p>

      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 22px;'>
        As a VIP, you're at the heart of everything we do &mdash; keep an eye out for special perks and
        priority treatment. Here's to your continued strength and balance.
        <br/>Với tư cách VIP, bạn sẽ nhận được những ưu đãi đặc biệt. Hẹn gặp bạn trên thảm tập!
      </p>

      <div style='text-align:center; margin: 26px 0;'>
        <a href='{BookingUrl}' style='background:#EA6A24;color:white;padding:14px 30px;border-radius:8px;text-decoration:none;font-weight:700;font-size:15px;display:inline-block;'>👑 Book your next class</a>
      </div>

      <p style='font-size: 13px; color: #5C5C5C; line-height: 1.7; margin: 16px 0 0;'>
        With gratitude,<br/><strong style='color:#1A1A1A;'>The Soul Pilates Team</strong>
      </p>";

    public const string SuperVipAchievedBody = @"
      <p style='font-size: 15px; color: #1A1A1A; margin: 0 0 18px;'>Incredible work, <strong>{ClientName}</strong>! 💎</p>

      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 18px;'>
        You've reached our highest tier &mdash; <strong>Super VIP</strong>. This is reserved for our most
        committed members, and you've more than earned it through your dedication both on and off the reformer. 💜
        <br/><br/>
        Bạn đã đạt tới cấp bậc cao nhất &mdash; <strong>Super VIP</strong>! Đây là sự ghi nhận dành cho những
        học viên tận tâm nhất của Soul Pilates.
      </p>

      <p style='font-size: 14px; color: #5C5C5C; line-height: 1.7; margin: 0 0 22px;'>
        Thank you for being an inspiration to everyone in our studio. We can't wait to keep growing stronger
        alongside you.
        <br/>Cảm ơn bạn đã là nguồn cảm hứng cho cả studio. Hẹn gặp bạn trong buổi tập tiếp theo!
      </p>

      <div style='text-align:center; margin: 26px 0;'>
        <a href='{BookingUrl}' style='background:#EA6A24;color:white;padding:14px 30px;border-radius:8px;text-decoration:none;font-weight:700;font-size:15px;display:inline-block;'>💎 Book your next class</a>
      </div>

      <p style='font-size: 13px; color: #5C5C5C; line-height: 1.7; margin: 16px 0 0;'>
        With deepest thanks,<br/><strong style='color:#1A1A1A;'>The Soul Pilates Team</strong>
      </p>";
}
