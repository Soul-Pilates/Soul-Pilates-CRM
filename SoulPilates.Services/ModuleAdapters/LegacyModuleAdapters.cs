using Microsoft.Extensions.DependencyInjection;

namespace SoulPilates.Services;

public static class LegacyModuleAdapters
{
    public static IServiceCollection AddLegacyModuleAdapters(this IServiceCollection services)
    {
        services.AddScoped<IReceiptRenderer, ReceiptRenderer>();
        return services;
    }
}
