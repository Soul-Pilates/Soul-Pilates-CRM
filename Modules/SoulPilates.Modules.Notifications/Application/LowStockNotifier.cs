using MongoDB.Driver;
using SoulPilates.Modules.Notifications.Contracts;

namespace SoulPilates.Modules.Notifications.Application;

internal sealed class LowStockNotifier(INotificationPublisher notifications) : ILowStockNotifier
{
    public Task NotifyAsync(string skuId, MerchandiseSku updated) =>
        notifications.PublishToRolesAsync(["Admin", "Manager", "Owner"], NotificationCategory.LowStock,
            new PushPayload
            {
                Title = "⚠️ Low stock",
                Body = $"{updated.Sku ?? skuId} — {updated.StockQuantity} left (threshold: {updated.ReorderThreshold})",
                Icon = "/icons/icon-192.png",
                Badge = "/icons/icon-192.png",
                Url = "/admin/products",
                Tag = $"lowstock-{skuId}",
            });
}
