using SoulPilates.Core.Entities;
using SoulPilates.Core.Notifications;

namespace SoulPilates.Core.Interfaces;

/// <summary>
/// CRUD + seed for the <see cref="NotificationRule"/> matrix. Used by the
/// admin Notification Matrix UI and the
/// <see cref="Services.NotificationPublisher"/> at decision time.
/// </summary>
public interface INotificationRuleService
{
    /// <summary>Return every rule. Order-insensitive — the UI groups
    /// client-side by category.</summary>
    Task<IReadOnlyList<NotificationRule>> GetAllAsync();

    /// <summary>Lookup for the publisher. Returns null when the seed
    /// hasn't run yet (the publisher treats null as "default-on").</summary>
    Task<NotificationRule?> GetRuleAsync(NotificationCategory category, string role);

    /// <summary>Upsert a single matrix cell.</summary>
    Task<NotificationRule> UpsertAsync(NotificationCategory category, string role,
        bool isEnabled, bool isLocked, bool emailFallbackEnabled);

    /// <summary>
    /// Idempotently insert a row for every <c>(Category × Role)</c> pair
    /// that doesn't already have one. Called once on startup by
    /// <see cref="API.HostedServices.NotificationSeederHostedService"/> so
    /// the admin matrix always renders a complete grid.
    /// </summary>
    Task<int> SeedDefaultsAsync();
}
