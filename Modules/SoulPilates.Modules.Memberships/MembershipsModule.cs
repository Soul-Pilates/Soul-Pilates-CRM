using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.Memberships.Application;
using SoulPilates.Modules.Memberships.Contracts;

namespace SoulPilates.Modules.Memberships;

public static class MembershipsModule
{
    public static IServiceCollection AddMembershipsModule(this IServiceCollection services)
    {
        services.AddScoped<IWalletService, WalletService>();
        services.AddHostedService<PackageExpiryBackgroundService>();
        services.AddScoped<IBookingPackages, BookingPackages>();
        services.AddScoped<IClientCredits, ClientCredits>();
        services.AddScoped<IRentalPackages, RentalPackages>();
        services.AddScoped<IPackageProvisioning, PackageProvisioning>();
        services.AddControllers().AddApplicationPart(typeof(MembershipsModule).Assembly);
        services.AddScoped<IRetentionPackages, RetentionPackages>();
        return services;
    }
}
