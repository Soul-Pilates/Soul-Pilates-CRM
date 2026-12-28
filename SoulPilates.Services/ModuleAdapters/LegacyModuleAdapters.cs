using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Core.Notifications;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

public static class LegacyModuleAdapters
{
    public static IServiceCollection AddLegacyModuleAdapters(this IServiceCollection services)
    {
        services.AddScoped<IClientNotifier, ClientNotifier>();
        services.AddScoped<IStripeOwnerQuery, StripeOwnerQuery>();
        services.AddScoped<ISkuInvoiceQuery, SkuInvoiceQuery>();
        services.AddScoped<ILowStockNotifier, LowStockNotifier>();
        services.AddScoped<IPackageEmail>(sp => sp.GetRequiredService<IEmailService>());
        services.AddScoped<IBookingEmail>(sp => sp.GetRequiredService<IEmailService>());
        services.AddScoped<IBookingPayments, BookingPayments>();
        services.AddScoped<IInstructorPayout, InstructorPayout>();
        services.AddScoped<IBookingNotifications, BookingNotifications>();
        return services;
    }
}

internal sealed class StripeOwnerQuery(MongoDbContext db) : IStripeOwnerQuery
{
    public Task<long> CountActiveRecipientsAsync(CancellationToken ct) =>
        db.GetCollection<OwnerProfile>("OwnerProfiles").CountDocumentsAsync(
            owner => owner.ReceivesStripePayouts == true && owner.IsActiveOwner == true, cancellationToken: ct);
}

internal sealed class SkuInvoiceQuery(MongoDbContext db) : ISkuInvoiceQuery
{
    public Task<bool> IsReferencedAsync(string skuId) =>
        db.GetCollection<Invoice>("Invoices").Find(i => i.Lines.Any(l => l.VariantId == skuId)).AnyAsync();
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
