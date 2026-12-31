using Microsoft.Extensions.DependencyInjection;
using System.Threading.Channels;
using Microsoft.Extensions.Configuration;
using SoulPilates.Modules.Notifications.Application;
using SoulPilates.Modules.Notifications.Contracts;

namespace SoulPilates.Modules.Notifications;

public static class NotificationsModule
{
    public static IServiceCollection AddNotificationsModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<IEmailLogService, EmailLogService>();
        services.AddScoped<IEmailService, EmailService>();
        services.AddScoped<IAccountEmail>(sp => sp.GetRequiredService<IEmailService>());
        services.AddScoped<IClientNotifier, ClientNotifier>();
        services.AddScoped<ILowStockNotifier, LowStockNotifier>();
        services.AddScoped<IPackageEmail>(sp => sp.GetRequiredService<IEmailService>());
        services.AddScoped<IBookingEmail>(sp => sp.GetRequiredService<IEmailService>());
        services.AddScoped<IBookingNotifications, BookingNotifications>();
        services.AddScoped<IReceiptEmail>(sp => sp.GetRequiredService<IEmailService>());
        services.AddScoped<IReimbursementNotifier, ReimbursementNotifier>();
        services.AddScoped<IReminderService, ReminderService>();
        services.AddScoped<IRetentionReminderService, RetentionReminderService>();
        services.AddScoped<IReviewRequestService, ReviewRequestService>();
        services.AddScoped<IBirthdayEmailService, BirthdayEmailService>();
        services.AddScoped<IVipEmailService, VipEmailService>();
        services.AddHostedService<BookingReminderBackgroundService>();
        services.AddHostedService<RetentionReminderBackgroundService>();
        services.AddHostedService<ReviewRequestBackgroundService>();
        services.AddHostedService<BirthdayEmailBackgroundService>();
        services.AddHostedService<VipEmailBackgroundService>();
        services.Configure<WebPushSettings>(configuration.GetSection("WebPush"));
        services.AddSingleton(_ => Channel.CreateUnbounded<PushJob>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false }));
        services.AddScoped<IPushService, PushService>();
        services.AddScoped<INotificationRuleService, NotificationRuleService>();
        services.AddScoped<INotificationPublisher, NotificationPublisher>();
        services.AddControllers().AddApplicationPart(typeof(NotificationsModule).Assembly);
        return services;
    }

    public static IServiceCollection AddPushWorkers(this IServiceCollection services)
    {
        services.AddHostedService<PushDispatcherService>();
        services.AddHostedService<ClassReminderJob>();
        services.AddHostedService<NotificationSeederHostedService>();
        return services;
    }
}
