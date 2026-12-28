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
        services.AddControllers().AddApplicationPart(typeof(MarketingModule).Assembly);
        return services;
    }
}
