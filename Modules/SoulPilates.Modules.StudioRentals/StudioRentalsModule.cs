using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.StudioRentals.Application;
using SoulPilates.Modules.StudioRentals.Contracts;

namespace SoulPilates.Modules.StudioRentals;

public static class StudioRentalsModule
{
    public static IServiceCollection AddStudioRentalsModule(this IServiceCollection services)
    {
        services.AddScoped<IStudioRentalService, StudioRentalService>();
        services.AddControllers().AddApplicationPart(typeof(StudioRentalsModule).Assembly);
        return services;
    }
}
