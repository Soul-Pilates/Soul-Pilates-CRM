using SoulPilates.Core.Interfaces;
using SoulPilates.Core.Notifications;

namespace SoulPilates.Tests.TestHelpers;

/// <summary>
/// Silent stub for <see cref="INotificationPublisher"/> so services that now
/// require the publisher can still be constructed in integration tests without
/// wiring Mongo / Push / Email infrastructure.
/// </summary>
public sealed class NoOpNotificationPublisher : INotificationPublisher
{
    public Task PublishAsync(string userId, NotificationCategory category, PushPayload payload)
        => Task.CompletedTask;

    public Task PublishToRolesAsync(IEnumerable<string> roles, NotificationCategory category, PushPayload payload)
        => Task.CompletedTask;
}
