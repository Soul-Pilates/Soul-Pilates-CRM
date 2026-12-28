using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Core.Notifications;

namespace SoulPilates.Services;

public static class LegacyModuleAdapters
{
    public static IServiceCollection AddLegacyModuleAdapters(this IServiceCollection services)
    {
        services.AddScoped<IClientNotifier, ClientNotifier>();
        services.AddScoped<ILowStockNotifier, LowStockNotifier>();
        services.AddScoped<IPackageEmail>(sp => sp.GetRequiredService<IEmailService>());
        services.AddScoped<IBookingEmail>(sp => sp.GetRequiredService<IEmailService>());
        services.AddScoped<IBookingNotifications, BookingNotifications>();
        services.AddScoped<IReceiptRenderer, ReceiptRenderer>();
        services.AddScoped<IReceiptEmail>(sp => sp.GetRequiredService<IEmailService>());
        services.AddScoped<IReimbursementNotifier, ReimbursementNotifier>();
        return services;
    }
}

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
