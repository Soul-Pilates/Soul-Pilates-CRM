using MongoDB.Driver;
using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.Payments.Application;
using SoulPilates.Modules.Payments.Contracts;

namespace SoulPilates.Modules.Payments;

public static class PaymentsModule
{
    public static IServiceCollection AddPaymentsModule(this IServiceCollection services)
    {
        services.AddScoped<PaymentService>();
        services.AddScoped<ISePayGateway, SePayGateway>();
        services.AddScoped<IGatewayNotifications>(sp => sp.GetRequiredService<PaymentService>());
        services.AddScoped<IReconciliation, Reconciliation>();
        services.AddHttpClient("sepay-reconciliation", client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHostedService<ReconciliationWorker>();
        services.AddScoped<SePaySettings>();
        services.AddScoped<ISePaySettings>(sp => sp.GetRequiredService<SePaySettings>());
        services.AddScoped<ISePayWebhook>(sp => sp.GetRequiredService<PaymentService>());
        services.AddScoped<ISePaySource>(sp => sp.GetRequiredService<SePaySettings>());
        services.AddScoped<ICashBalanceUndo>(sp => sp.GetRequiredService<PaymentService>());
        services.AddScoped<IPaymentService>(sp => sp.GetRequiredService<PaymentService>());
        services.AddScoped<IPayOsService>(sp => sp.GetRequiredService<PaymentService>());
        services.AddScoped<IBookingPayments, BookingPayments>();
        services.AddScoped<IInvoicePayments, InvoicePayments>();
        services.AddHostedService<PayOsReconciliationWorker>();
        services.AddControllers().AddApplicationPart(typeof(PaymentsModule).Assembly);
        services.AddScoped<ICollectedPayments, CollectedPayments>();
        return services;
    }

    public static IServiceCollection AddPayOsGateway(this IServiceCollection services)
    {
        services.AddHttpClient<IPayOsGateway, PayOsGateway>(http => http.Timeout = TimeSpan.FromSeconds(6))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddScoped<ICollectedPayments, CollectedPayments>();
        return services;
    }

    // CLI only. Importing historical rows must not start API workers or trigger live workflows.
    public static IPaymentsImport CreateImport(IMongoDatabase db) => new PaymentsImport(db);
}
