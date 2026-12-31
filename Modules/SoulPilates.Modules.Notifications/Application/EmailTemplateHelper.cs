using SoulPilates.Modules.Notifications.Contracts;
using System.Net;

namespace SoulPilates.Modules.Notifications.Application;

/// <summary>
/// Owns the shared HTML chrome that every Soul Pilates transactional
/// email wears (header band, content card, address footer). Extracted
/// in P3-S07 so the four existing templates plus the upcoming P3-S08
/// reminder template share one source of truth — a brand-colour or
/// footer change becomes a single-spot edit instead of five.
/// </summary>
internal static class EmailTemplateHelper
{
    /// <summary>
    /// Hardcoded studio location used in the address footer and
    /// (in the .ics LOCATION field) the calendar invite. Q3-S07-1 = A
    /// approves a hardcoded constant for this slice; promote to a
    /// <c>StudioAddressSettings</c> config block when the owner
    /// confirms the precise street address.
    /// </summary>
    public const string StudioLocation = "Soul Pilates Da Nang, Vietnam";

    /// <summary>
    /// Wrap a per-template <paramref name="innerHtml"/> body in the
    /// shared chrome. Output is a complete <c>&lt;!DOCTYPE html&gt;</c>
    /// document ready for <c>MailMessage.Body</c>.
    /// </summary>
    /// <param name="heading">Big header inside the content card (English).</param>
    /// <param name="subtitleVi">
    /// Smaller Vietnamese subtitle directly below the heading. Bilingual
    /// presentation matches the existing four templates (Eng/Vie pairs
    /// throughout the body); the studio's clientele is bilingual.
    /// </param>
    /// <param name="innerHtml">
    /// The per-template body content. Caller is responsible for HTML-
    /// encoding any user-supplied data inside this fragment — use
    /// <see cref="EncodeText"/> for that.
    /// </param>
    /// <param name="footerNote">
    /// Optional extra line above the address footer (e.g. "Keep this
    /// email for your records"). Rendered at 12px muted-grey.
    /// </param>
    public static string Layout(
        string heading,
        string subtitleVi,
        string innerHtml,
        string? footerNote = null)
    {
        var footerNoteHtml = string.IsNullOrWhiteSpace(footerNote)
            ? string.Empty
            : $@"
      <p style='font-size: 13px; color: #5C5C5C; line-height: 1.6; margin: 20px 0 0;'>{footerNote}</p>";

        // Premium re-skin aligned to the customer-site theme (customer.css):
        // warm ivory canvas (#FAFAF8), soft charcoal header (#2C2C2C) with an
        // orange brand accent (#EA6A24), rounded white card, hairline borders
        // (#E8E5E0), Inter type. Kept as inline styles + a table shell for
        // maximum email-client compatibility.
        return $@"
<!DOCTYPE html>
<html>
<head>
  <meta charset='UTF-8'>
  <meta name='viewport' content='width=device-width, initial-scale=1'>
  <meta name='color-scheme' content='light'>
</head>
<body style='margin: 0; padding: 0; background: #FAFAF8;'>
  <div style='display:none; max-height:0; overflow:hidden; opacity:0;'>{subtitleVi}</div>
  <table role='presentation' width='100%' cellpadding='0' cellspacing='0' style='background: #FAFAF8; padding: 40px 16px;'>
    <tr>
      <td align='center'>
        <table role='presentation' width='560' cellpadding='0' cellspacing='0' style='max-width: 560px; width: 100%; background: #FFFFFF; border: 1px solid #E8E5E0; border-radius: 18px; overflow: hidden; box-shadow: 0 8px 24px rgba(0,0,0,0.06); font-family: Inter, -apple-system, BlinkMacSystemFont, ""Segoe UI"", Arial, sans-serif;'>
          <!-- Header -->
          <tr>
            <td style='background: #2C2C2C; padding: 30px 40px; text-align: center;'>
              <div style='font-size: 22px; font-weight: 700; letter-spacing: 0.5px; color: #FFFFFF; font-family: Inter, Arial, sans-serif;'>Soul<span style='color: #EA6A24;'>&middot;</span>Pilates</div>
              <div style='margin-top: 6px; font-size: 11px; font-weight: 600; letter-spacing: 3px; color: #EA6A24;'>DA NANG STUDIO</div>
            </td>
          </tr>
          <!-- Orange accent rule -->
          <tr><td style='height: 3px; background: #EA6A24; line-height: 3px; font-size: 0;'>&nbsp;</td></tr>
          <!-- Content -->
          <tr>
            <td style='padding: 36px 40px 12px;'>
              <h2 style='font-size: 21px; font-weight: 700; color: #1A1A1A; margin: 0 0 4px; line-height: 1.3;'>{heading}</h2>
              <p style='color: #9B9B9B; font-size: 13px; margin: 0 0 26px; font-weight: 500;'>{subtitleVi}</p>
{innerHtml}{footerNoteHtml}
            </td>
          </tr>
          <!-- Footer -->
          <tr>
            <td style='padding: 8px 40px 32px;'>
              <div style='border-top: 1px solid #E8E5E0; padding-top: 22px;'>
                <p style='font-size: 12px; color: #5C5C5C; line-height: 1.7; margin: 0;'>
                  📍 <strong style='color: #1A1A1A;'>{StudioLocation}</strong><br/>
                  <a href='https://soulpilates.com.vn' style='color: #EA6A24; text-decoration: none;'>soulpilates.com.vn</a>
                </p>
                <p style='font-size: 11px; color: #9B9B9B; line-height: 1.6; margin: 14px 0 0;'>
                  You're receiving this because you have an account or booking with Soul Pilates.
                </p>
              </div>
            </td>
          </tr>
        </table>
      </td>
    </tr>
  </table>
</body>
</html>";
    }

    /// <summary>
    /// SPM-76 substitution. Replaces every <c>{Token}</c> in
    /// <paramref name="template"/> with its value from <paramref name="values"/>.
    /// Plain ordinal <see cref="string.Replace(string,string)"/> per key — the
    /// same trivial convention the editable templates document, with no regex so
    /// an unrecognised <c>{...}</c> that isn't a known key is simply left untouched
    /// (it never matches a dictionary entry). Values are substituted verbatim, so
    /// callers MUST pre-encode any user-supplied field with <see cref="EncodeText"/>
    /// before adding it to the dictionary — exactly as the legacy interpolated
    /// templates did.
    /// </summary>
    public static string Render(string template, IReadOnlyDictionary<string, string> values)
    {
        if (string.IsNullOrEmpty(template)) return template ?? string.Empty;
        var result = template;
        foreach (var kv in values)
        {
            result = result.Replace("{" + kv.Key + "}", kv.Value ?? string.Empty);
        }
        return result;
    }

    /// <summary>
    /// HTML-encode a string before interpolating it into a template
    /// body. Wraps <see cref="WebUtility.HtmlEncode"/> with a null-safe
    /// guard so callers don't have to.
    ///
    /// <para>
    /// The receipt template already does this for client-supplied
    /// fields; the booking-confirmation template currently doesn't,
    /// which would break (or worse) on a name like <c>"O'Connor &amp; Co"</c>.
    /// Use this everywhere user data crosses the template boundary.
    /// </para>
    /// </summary>
    public static string EncodeText(string? raw)
        => string.IsNullOrEmpty(raw) ? string.Empty : WebUtility.HtmlEncode(raw);
}
