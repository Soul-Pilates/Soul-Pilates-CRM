using Microsoft.Extensions.Configuration;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Services;
using SoulPilates.Tests.TestHelpers;

namespace SoulPilates.Tests.Services;

internal static class AccountingFixtureServices
{
    public static InvoiceService Invoices(MongoDbContext context, IDocumentRenderer renderer, IEmailService email,
        IMerchandiseSkuService skus, IAuditLogger audit)
    {
        var db = context.Database;
        var products = new ProductService(db);
        return new InvoiceService(db, new ReceiptRenderer(renderer), email, skus, audit, new InvoicePayments(db),
            new InvoiceBookings(db), new InvoiceReferrals(db, products), new PackageProvisioning(db),
            products, new ClientDirectory(db));
    }

    public static PaymentService Payments(MongoDbContext context, ISettingsService settings,
        Microsoft.Extensions.Logging.ILogger<PaymentService> logger, IAuditLogger audit,
        INotificationPublisher notifications, IInvoiceService invoices, IWalletService wallet,
        IEmailService email, IPayOsGateway? gateway = null, ISePaySource? sePay = null)
    {
        var db = context.Database;
        return new PaymentService(db, settings, logger, audit, new BookingNotifications(notifications),
            invoices, wallet, email, new CheckoutBookings(db), new BookingInvoices(db, new InvoicePayments(db)),
            new ProductService(db), new BookingPackages(db), new StaffDirectory(db), new ClientDirectory(db),
            new RosterAccounts(db), gateway, sePay);
    }

    public static MerchandiseSkuService Inventory(MongoDbContext db, INotificationPublisher? notifications = null) =>
        new(db.Database, new SkuInvoiceQuery(db.Database), new LowStockNotifier(notifications ?? new NoOpNotificationPublisher()));

    public static StaffService Staff(MongoDbContext db, IStaffRateRevisionService revisions) =>
        new(db.Database, revisions, new ClientDirectory(db.Database),
            new StaffLogins(db.Database, new StaffDirectory(db.Database)));

    public static SettingsService Settings(MongoDbContext db) =>
        new(db.Database, new StripeOwnerQuery(db), new ConfigurationManager { ["JwtSettings:Secret"] = "isolated-test-settings-only" });

    public static AccountingService Accounting(MongoDbContext db, ISettingsService settings,
        IOwnerService owners, IOwnerLoanService loans) =>
        new(db, settings, owners, loans, new NoOpAuditLogger(), new NoOpNotificationPublisher(),
            new PayrollService(db, new StaffRateRevisionService(db.Database)),
            new ReceptionistKpiService(db, settings, new StaffShiftService(db.Database)), new StaffKpiService(db, owners));
}
