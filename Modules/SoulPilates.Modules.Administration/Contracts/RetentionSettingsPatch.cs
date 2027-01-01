namespace SoulPilates.Modules.Administration.Contracts;

/// <summary>
/// Partial-update DTO for the retention-reminder slice of
/// <see cref="GlobalSettings"/>. Used by the admin Notifications-tab "Save
/// Retention Settings" button so we don't drag along unrelated financial
/// fields (which the full-document <c>UpdateAsync</c> path requires to
/// satisfy the Marketing+Savings+Owners=100 invariant).
/// </summary>
public sealed class RetentionSettingsPatch
{
    public bool EnableRetentionReminders { get; set; } = true;

    /// <summary>Days of inactivity before a customer becomes eligible for a reminder.</summary>
    public int RetentionReminderInactivityDays { get; set; } = 14;

    /// <summary>How often the background job scans for eligible customers, in hours.</summary>
    public int RetentionReminderTickHours { get; set; } = 12;

    /// <summary>
    /// Minimum credits remaining on the package before we bother nudging.
    /// Customers with zero credits should be on a re-buy nudge, not a check-in reminder.
    /// </summary>
    public int RetentionReminderMinCreditsRemaining { get; set; } = 1;

    /// <summary>
    /// Window labels (e.g. <c>"14d"</c>, <c>"30d"</c>) that drive idempotent
    /// fan-out in <c>RetentionReminderBackgroundService</c>. Each window sends
    /// at most one email per package; tracked on <c>ClientPackage.RetentionRemindersSent</c>.
    /// </summary>
    public List<string> RetentionReminderWindows { get; set; } = new();
}
