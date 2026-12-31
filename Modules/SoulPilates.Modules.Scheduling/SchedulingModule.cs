using MongoDB.Driver;
using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.Scheduling.Application;
using SoulPilates.Modules.Scheduling.Contracts;

namespace SoulPilates.Modules.Scheduling;

public static class SchedulingModule
{
    public static IServiceCollection AddSchedulingModule(this IServiceCollection services)
    {
        services.AddScoped<ISchedulingService, SchedulingService>();
        services.AddScoped<IWaitlistService, WaitlistService>();
        services.AddScoped<ICustomerBookingService, CustomerBookingService>();
        services.AddHostedService<ScheduleMaterialiserBackgroundService>();
        services.AddHostedService<ReservationCleanupBackgroundService>();
        services.AddScoped<IPackageSessions, PackageSessions>();
        services.AddScoped<IClientActivity, ClientActivity>();
        services.AddScoped<IInstructorSchedule, InstructorSchedule>();
        services.AddScoped<IRentalSchedule, RentalSchedule>();
        services.AddScoped<IInvoiceBookings, InvoiceBookings>();
        services.AddScoped<ICheckoutBookings, CheckoutBookings>();
        services.AddControllers().AddApplicationPart(typeof(SchedulingModule).Assembly);
        services.AddScoped<IPayrollSchedule, PayrollSchedule>();
        services.AddScoped<IOfferBookings, OfferBookings>();
        services.AddScoped<IReminderSchedule, ReminderSchedule>();
        return services;
    }

    // This job starts after the host's seeders, as it can finalize rental invoices.
    public static IServiceCollection AddSessionCompletionWorker(this IServiceCollection services) =>
        services.AddHostedService<SessionCompletionBackgroundService>();

    // CLI only. Importing historical rows must not start API workers or trigger live workflows.
    public static ISchedulingImport CreateImport(IMongoDatabase db) => new SchedulingImport(db);
}
