using MongoDB.Driver;
using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.Payroll.Application;
using SoulPilates.Modules.Payroll.Contracts;

namespace SoulPilates.Modules.Payroll;

public static class PayrollModule
{
    public static IServiceCollection AddPayrollModule(this IServiceCollection services)
    {
        services.AddScoped<IPayrollService, PayrollService>();
        services.AddScoped<IReceptionistKpiService, ReceptionistKpiService>();
        services.AddScoped<IInstructorService, InstructorService>();
        services.AddScoped<IInstructorPayout, InstructorPayout>();
        services.AddScoped<IInvoiceReferrals, InvoiceReferrals>();
        services.AddScoped<IBonusService, BonusService>();
        services.AddScoped<IPayrollSummary, PayrollSummary>();
        services.AddControllers().AddApplicationPart(typeof(PayrollModule).Assembly);
        return services;
    }

    // CLI only. Importing historical rows must not start API workers or trigger live workflows.
    public static IPayrollImport CreateImport(IMongoDatabase db) => new PayrollImport(db);
}
