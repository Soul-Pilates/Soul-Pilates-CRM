using SoulPilates.Modules.Notifications.Contracts;

namespace SoulPilates.Modules.Notifications.Application;

internal sealed class ReimbursementNotifier(INotificationPublisher notifications) : IReimbursementNotifier
{
    public async Task NotifyAsync(ReimbursementSettleBatch batch, string? userId, int year, int month)
    {
        var payload = new PushPayload
        {
            Title = "✅ Reimbursement settled",
            Body  = $"VND {batch.TotalAmount:N0} paid to {batch.StaffName} for {year}-{month:D2}",
            Icon  = "/icons/icon-192.png",
            Badge = "/icons/icon-192.png",
            Url   = "/admin/washout",
            Tag   = $"reimburse-{batch.Id}",
        };

        if (!string.IsNullOrWhiteSpace(userId))
        {
            await notifications.PublishAsync(
                userId, NotificationCategory.ReimbursementSettled, payload);
        }

        // Also ping admins.
        await notifications.PublishToRolesAsync(
            new[] { "Admin", "Owner" }, NotificationCategory.ReimbursementSettled, payload);
    }
}
