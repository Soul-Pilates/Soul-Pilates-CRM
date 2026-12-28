using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.Billing.Application;
using SoulPilates.Modules.Billing.Contracts;

namespace SoulPilates.Modules.Billing;

public static class BillingModule
{
    public static IServiceCollection AddBillingModule(this IServiceCollection services)
    {
        services.AddScoped<IBookingInvoices, BookingInvoices>();
        services.AddScoped<IRentalBilling, RentalBilling>();
        return services;
    }
}
