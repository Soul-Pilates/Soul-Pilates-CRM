using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.Staff.Application;
using SoulPilates.Modules.Staff.Contracts;

namespace SoulPilates.Modules.Staff;

public static class StaffModule
{
    public static IServiceCollection AddStaffModule(this IServiceCollection services)
    {
        services.AddScoped<IStaffService, StaffService>();
        services.AddScoped<IStaffRateRevisionService, StaffRateRevisionService>();
        services.AddScoped<IStaffShiftService, StaffShiftService>();
        services.AddScoped<IStaffDirectory, StaffDirectory>();
        services.AddScoped<IRentalStaffQuery, StaffDirectory>();
        services.AddControllers().AddApplicationPart(typeof(StaffModule).Assembly);
        services.AddScoped<IFinanceStaff, FinanceStaff>();
        return services;
    }
}
