using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.Accounting.Application;
using SoulPilates.Modules.Accounting.Contracts;

namespace SoulPilates.Modules.Accounting;

public static class AccountingModule
{
    public static IServiceCollection AddAccountingModule(this IServiceCollection services)
    {
        services.AddScoped<IAccountingService, AccountingService>();
        services.AddScoped<IOwnerService, OwnerService>();
        services.AddScoped<IOwnerLoanService, OwnerLoanService>();
        services.AddScoped<IFundPoolService, FundPoolService>();
        services.AddHostedService<OwnerSeederHostedService>();
        services.AddScoped<IStaffPayables, StaffPayables>();
        services.AddScoped<IStripeOwnerQuery, StripeOwnerQuery>();
        services.AddScoped<IMonthLock, MonthLock>();
        services.AddScoped<IStaffKpiService, StaffKpiService>();
        services.AddControllers().AddApplicationPart(typeof(AccountingModule).Assembly);
        services.AddScoped<ISalaryExpenses, SalaryExpenses>();
        return services;
    }
}
