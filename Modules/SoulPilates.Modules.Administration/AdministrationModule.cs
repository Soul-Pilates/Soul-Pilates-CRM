using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.Administration.Application;
using SoulPilates.Modules.Administration.Contracts;

namespace SoulPilates.Modules.Administration;

public static class AdministrationModule
{
    public static IServiceCollection AddAdministrationModule(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<ISettingsService, SettingsService>();
        services.AddScoped<IAuditLogger, AuditLogger>();
        services.AddScoped<IAuditLogService, AuditLogService>();
        services.AddControllers().AddApplicationPart(typeof(AdministrationModule).Assembly);
        return services;
    }
}
