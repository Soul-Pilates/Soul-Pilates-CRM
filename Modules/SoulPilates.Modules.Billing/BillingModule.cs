using SoulPilates.Modules.Billing.Infrastructure.Documents;
using MongoDB.Driver;
using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.Billing.Application;
using SoulPilates.Modules.Billing.Contracts;

namespace SoulPilates.Modules.Billing;

public static class BillingModule
{
    public static IServiceCollection AddBillingModule(this IServiceCollection services)
    {
        services.AddSingleton<IDocumentRenderer, QuestPdfDocumentRenderer>();
        services.AddScoped<IReceiptRenderer, ReceiptRenderer>();
        services.AddScoped<IBookingInvoices, BookingInvoices>();
        services.AddScoped<IRentalBilling, RentalBilling>();
        services.AddScoped<IInvoiceService, InvoiceService>();
        services.AddScoped<ISkuInvoiceQuery, SkuInvoiceQuery>();
        services.AddControllers().AddApplicationPart(typeof(BillingModule).Assembly);
        services.AddScoped<IFinanceInvoices, FinanceInvoices>();
        services.AddScoped<IInvoiceRedemptions, InvoiceRedemptions>();
        return services;
    }

    // CLI only. Importing historical rows must not start API workers or trigger live workflows.
    public static IBillingImport CreateImport(IMongoDatabase db) => new BillingImport(db);
}
