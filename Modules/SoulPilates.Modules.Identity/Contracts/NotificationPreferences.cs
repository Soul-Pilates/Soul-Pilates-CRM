namespace SoulPilates.Modules.Identity.Contracts;

/// <summary>
/// Per-user notification overrides, embedded as a sub-document on
/// <see cref="User"/>. Sparse by design — only categories the user has
/// explicitly toggled appear in <see cref="CategoryOverrides"/>; missing
/// keys defer to the admin matrix's <c>IsEnabled</c> default.
///
/// <para>Stored as a nullable property: <c>null</c> means "user has never
/// touched their notification settings" and the publisher treats that as
/// "all defaults from the matrix".</para>
/// </summary>
public class NotificationPreferences
{
    /// <summary>Master switch. False = no notifications at all, regardless
    /// of category, role rule, or per-category override. Maps to the big
    /// "Pause notifications" toggle at the top of the profile modal.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Master email opt-in. False = push only; missed pushes drop
    /// silently rather than falling back to email.</summary>
    public bool EmailFallbackEnabled { get; set; } = true;

    /// <summary>
    /// Sparse per-category overrides. Key is the
    /// <see cref="Notifications.NotificationCategory"/> name (matching the
    /// rule's Bson string representation). Missing keys = inherit
    /// <c>NotificationRule.IsEnabled</c>. Locked rules ignore this map.
    /// </summary>
    public Dictionary<string, bool> CategoryOverrides { get; set; } = new();
}
