using SoulPilates.Modules.Notifications.Contracts;

namespace SoulPilates.Modules.Notifications.Application;

internal sealed class ClientNotifier(INotificationPublisher notifications) : IClientNotifier
{
    public async Task NotifyNewClientAsync(Client client)
    {
        var payload = new PushPayload
        {
            Title = "New client added",
            Body  = $"{client.FullName} - {client.PhoneCountryCode}{client.PhoneNumber}",
            Icon  = "/icons/icon-192.png",
            Badge = "/icons/icon-192.png",
            Url   = $"/admin/client-profile?id={client.Id}",
            Tag   = $"newclient-{client.Id}",
        };
        await notifications.PublishToRolesAsync(
            new[] { "Admin", "Manager", "Owner" },
            NotificationCategory.NewClient,
            payload);
    }
}
