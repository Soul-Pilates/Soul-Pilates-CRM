namespace SoulPilates.Modules.Notifications.Contracts;

/// <summary>
/// Issue #5 — sends retention check-in reminders to package holders who
/// have lapsed beyond the studio's configured inactivity windows.
/// Implemented by <c>RetentionReminderService</c>.
/// </summary>
public interface IRetentionReminderService
{
    /// <summary>
    /// Scans active client packages and emails the next-due reminder for
    /// each configured inactivity window. Returns the count of emails
    /// dispatched. Safe to call repeatedly — each (package, window) pair
    /// is tracked idempotently on <c>ClientPackage.RetentionRemindersSent</c>.
    /// </summary>
    Task<int> SendDueRemindersAsync(DateTime nowUtc, CancellationToken ct = default);

    /// <summary>
    /// SPM-127 — one-click unsubscribe: flips the client identified by the opaque
    /// <paramref name="token"/> to opted-out of retention reminders. Idempotent;
    /// returns false when no client matches the token.
    /// </summary>
    Task<bool> UnsubscribeByTokenAsync(string token, CancellationToken ct = default);
}
