using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.Marketing.Application;
using SoulPilates.Modules.Marketing.Contracts;

namespace SoulPilates.Modules.Marketing;

public static class MarketingModule
{
    public static IServiceCollection AddMarketingModule(this IServiceCollection services)
    {
        services.AddScoped<IPartnerService, PartnerService>();
        services.AddScoped<IReviewUploadService, ReviewUploadService>();
        services.AddScoped<IApprovedReviews, ApprovedReviews>();
        services.AddScoped<IVoucherTrafficService, VoucherTrafficService>();
        // First-party web-analytics (visitor + booking-funnel tracking).
        services.AddHttpClient("geoip");
        services.AddSingleton<IGeoIpResolver, GeoIpResolver>();
        services.AddScoped<IVisitorAnalyticsService, VisitorAnalyticsService>();

        services.AddScoped<IVoucherService, VoucherService>();
        services.AddScoped<IPromotionService, PromotionService>();
        // Meta (Facebook/Instagram) Conversions API — server-side event sender.
        services.AddHttpClient<IMetaConversionsService, MetaConversionsService>();
        services.AddHttpClient<ITiktokEventsService, TiktokEventsService>();
        services.AddControllers().AddApplicationPart(typeof(MarketingModule).Assembly);
        return services;
    }
}
