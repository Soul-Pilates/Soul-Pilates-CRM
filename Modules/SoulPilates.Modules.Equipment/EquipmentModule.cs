using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.Equipment.Application;
using SoulPilates.Modules.Equipment.Contracts;
using SoulPilates.Modules.Equipment.Infrastructure;

namespace SoulPilates.Modules.Equipment;

public static class EquipmentModule
{
    public static IServiceCollection AddEquipmentModule(this IServiceCollection services)
    {
        services.AddScoped<IEquipmentRepository, MongoEquipmentRepository>();
        services.AddScoped<IEquipmentService, EquipmentService>();
        services.AddControllers().AddApplicationPart(typeof(EquipmentModule).Assembly);
        return services;
    }
}
