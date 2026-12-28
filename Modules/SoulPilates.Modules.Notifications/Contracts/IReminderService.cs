using System;
using System.Threading;
using System.Threading.Tasks;

namespace SoulPilates.Modules.Notifications.Contracts;

/// <summary>
/// Scans for upcoming bookings that are due a reminder (24h or 1h
/// before the class) and dispatches them. P3-S08 — class-reminder
/// background job — runs hourly via
/// <c>BookingReminderBackgroundService</c>, but is exposed via this
/// abstraction so admin endpoints and tests can fire the workflow
/// deterministically.
/// </summary>
public interface IReminderService
{
    /// <summary>
    /// Find every <c>BOOKED</c> or <c>CHECKED_IN</c> attendance whose
    /// session start time falls inside the 24h-window
    /// (<c>[nowUtc + 23h, nowUtc + 24h)</c>) or the 1h-window
    /// (<c>[nowUtc + 30min, nowUtc + 1h)</c>) AND whose
    /// <c>RemindersSent</c> list does NOT already contain the matching
    /// tag, send the reminder email, then append the tag.
    ///
    /// <para>
    /// Send-then-tag ordering matters: if the email dispatch throws,
    /// the tag is not appended, so the next hourly tick will retry.
    /// Idempotency lives in MongoDB, so process restarts cannot cause
    /// double-sends.
    /// </para>
    ///
    /// <para>The 30-min cushion on the 1h window is intentional —
    /// hourly ticks could otherwise land a "starts in 1 hour" email
    /// 5 minutes before the class, which the studio considers worse
    /// than no reminder at all.</para>
    /// </summary>
    /// <param name="nowUtc">
    /// Reference clock for window calculation. Taken as a parameter
    /// rather than read from <c>DateTime.UtcNow</c> so tests can pin
    /// time deterministically.
    /// </param>
    /// <returns>The count of reminder emails dispatched.</returns>
    Task<int> SendDueRemindersAsync(DateTime nowUtc, CancellationToken cancellationToken);
}
