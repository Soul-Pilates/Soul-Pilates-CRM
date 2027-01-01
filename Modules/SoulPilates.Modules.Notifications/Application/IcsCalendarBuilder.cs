using SoulPilates.Modules.Notifications.Contracts;
using System.Globalization;
using System.Text;

namespace SoulPilates.Modules.Notifications.Application;

/// <summary>
/// Emits RFC 5545 (iCalendar) VCALENDAR/VEVENT byte-arrays that Apple Mail,
/// Google Calendar, and Outlook all recognise as one-tap calendar invites.
///
/// <para>
/// Why a hand-rolled emitter and not <c>Ical.Net</c>? The full library
/// pulls in ~800KB of dependencies and exposes 40+ properties we don't
/// need. The single-event "REQUEST"/"CANCEL" forms are seven required
/// lines of plain text — simpler to own outright.
/// </para>
///
/// <para>
/// Used by <see cref="EmailService.SendBookingConfirmationAsync"/> (which
/// attaches a <c>METHOD:REQUEST</c> ICS so the client can one-tap "Add to
/// Calendar") and <see cref="EmailService.SendClassCancelledAsync"/>
/// (which attaches a <c>METHOD:CANCEL</c> ICS using the SAME UID so
/// calendar clients reconcile and remove the previously-added event —
/// Q3-S07-3 = A).
/// </para>
/// </summary>
internal static class IcsCalendarBuilder
{
    /// <summary>
    /// Static product identifier per RFC 5545 §3.7.3. Format is loosely
    /// defined ("globally unique identifier"); the IANA-registered shape
    /// is a reverse-DNS string. We pick something stable so calendar
    /// clients can attribute imports to "Soul Pilates" in their UI.
    /// </summary>
    private const string ProdId = "-//Soul Pilates Da Nang//Booking//EN";

    /// <summary>
    /// Build a single-event invite. The returned byte-array is UTF-8
    /// encoded and ready to drop into <c>new Attachment(stream, name,
    /// "text/calendar")</c>.
    /// </summary>
    /// <param name="uid">
    /// Globally-unique event ID per §3.8.4.7. We use
    /// <c>{bookingReference}@soulpilates.com.vn</c> so the matching
    /// cancellation can reference the same UID and clients reconcile.
    /// </param>
    /// <param name="startUtc">Event start. MUST be UTC — caller's job to convert.</param>
    /// <param name="endUtc">Event end. MUST be UTC.</param>
    /// <param name="summary">Calendar entry title (e.g. <c>"Pilates Mat — Anna"</c>).</param>
    /// <param name="description">Optional body shown in event detail view.</param>
    /// <param name="location">Optional venue string. Phones can route from this.</param>
    public static byte[] BuildEventInvite(
        string uid,
        DateTime startUtc,
        DateTime endUtc,
        string summary,
        string? description = null,
        string? location = null)
    {
        return BuildVCalendar(
            method: "REQUEST",
            uid: uid,
            startUtc: startUtc,
            endUtc: endUtc,
            summary: summary,
            description: description,
            location: location,
            status: "CONFIRMED");
    }

    /// <summary>
    /// Build a cancellation for an event previously sent via
    /// <see cref="BuildEventInvite"/>. The UID MUST match the original;
    /// calendar clients use it to find and remove the entry.
    /// (RFC 5546 §3.2.5 "Cancelling an Event".)
    /// </summary>
    public static byte[] BuildEventCancellation(
        string uid,
        DateTime startUtc,
        DateTime endUtc,
        string summary)
    {
        return BuildVCalendar(
            method: "CANCEL",
            uid: uid,
            startUtc: startUtc,
            endUtc: endUtc,
            summary: summary,
            description: null,
            location: null,
            status: "CANCELLED");
    }

    private static byte[] BuildVCalendar(
        string method,
        string uid,
        DateTime startUtc,
        DateTime endUtc,
        string summary,
        string? description,
        string? location,
        string status)
    {
        // Build with explicit \r\n line endings — RFC 5545 §3.1 mandates
        // CRLF and some strict parsers (notably Outlook desktop) reject
        // bare-LF feeds.
        var sb = new StringBuilder();
        sb.Append("BEGIN:VCALENDAR\r\n");
        sb.Append("VERSION:2.0\r\n");
        sb.Append("PRODID:").Append(ProdId).Append("\r\n");
        sb.Append("METHOD:").Append(method).Append("\r\n");
        sb.Append("CALSCALE:GREGORIAN\r\n");
        sb.Append("BEGIN:VEVENT\r\n");
        sb.Append("UID:").Append(uid).Append("\r\n");
        sb.Append("DTSTAMP:").Append(FormatUtc(DateTime.UtcNow)).Append("\r\n");
        sb.Append("DTSTART:").Append(FormatUtc(startUtc)).Append("\r\n");
        sb.Append("DTEND:").Append(FormatUtc(endUtc)).Append("\r\n");
        sb.Append("SUMMARY:").Append(EscapeText(summary)).Append("\r\n");
        if (!string.IsNullOrWhiteSpace(description))
            sb.Append("DESCRIPTION:").Append(EscapeText(description)).Append("\r\n");
        if (!string.IsNullOrWhiteSpace(location))
            sb.Append("LOCATION:").Append(EscapeText(location)).Append("\r\n");
        sb.Append("STATUS:").Append(status).Append("\r\n");
        // SEQUENCE = 0 for invites, > 0 for updates. Cancellations bump
        // it so clients prefer the latest update over an earlier invite.
        sb.Append("SEQUENCE:").Append(method == "CANCEL" ? "1" : "0").Append("\r\n");
        sb.Append("END:VEVENT\r\n");
        sb.Append("END:VCALENDAR\r\n");

        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    /// <summary>
    /// RFC 5545 §3.3.5 form 2 — UTC date-time in basic ISO 8601 format
    /// without separators, suffixed with <c>Z</c>. Apple Calendar
    /// requires this exact shape; Google is more lenient but works.
    /// </summary>
    private static string FormatUtc(DateTime utc)
        => utc.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// Escape per RFC 5545 §3.3.11. Order matters — backslash MUST be
    /// escaped first so the subsequent escapes don't double-encode their
    /// own backslashes.
    /// </summary>
    private static string EscapeText(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        return raw
            .Replace("\\", @"\\")
            .Replace(";", @"\;")
            .Replace(",", @"\,")
            .Replace("\r\n", @"\n")
            .Replace("\n", @"\n")
            .Replace("\r", @"\n");
    }
}
