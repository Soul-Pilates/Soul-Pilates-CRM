using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.Reporting.Application;
using SoulPilates.Modules.Reporting.Contracts;

namespace SoulPilates.Modules.Reporting;

public static class ReportingModule
{
    public static IServiceCollection AddReportingModule(this IServiceCollection services)
    {
        services.AddScoped<IAnalyticsService, AnalyticsService>();
        services.AddScoped<IExportService, ExportService>();
        services.AddScoped<ICashReconciliationService, CashReconciliationService>();
        services.AddControllers().AddApplicationPart(typeof(ReportingModule).Assembly);
        return services;
    }
}
