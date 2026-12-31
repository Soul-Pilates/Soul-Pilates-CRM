using SoulPilates.Persistence.MongoDB;
using SoulPilates.Modules.Billing.Infrastructure.Documents;
using Microsoft.Extensions.Configuration;
using SoulPilates.Tests.TestHelpers;

namespace SoulPilates.Tests.Services;

internal static class AccountingFixtureServices
{
    public static InvoiceService Invoices(MongoDbContext context, IDocumentRenderer renderer, IEmailService email,
        IMerchandiseSkuService skus, IAuditLogger audit)
    {
        var db = context.Database;
        var products = new ProductService(db);
        return new InvoiceService(db, new ReceiptRenderer(renderer), email, skus, audit, new InvoicePayments(db, new FinanceInvoices(db)),
            new InvoiceBookings(db), new InvoiceReferrals(db, products, new PartnerService(db)), new PackageProvisioning(db),
            products, new ClientDirectory(db));
    }

    public static PaymentService Payments(MongoDbContext context, ISettingsService settings,
        Microsoft.Extensions.Logging.ILogger<PaymentService> logger, IAuditLogger audit,
        INotificationPublisher notifications, IInvoiceService invoices, IWalletService wallet,
        IEmailService email, IPayOsGateway? gateway = null, ISePaySource? sePay = null)
    {
        var db = context.Database;
        return new PaymentService(db, settings, logger, audit, new BookingNotifications(notifications),
            invoices, wallet, email, new CheckoutBookings(db), new BookingInvoices(db, new InvoicePayments(db, new FinanceInvoices(db))),
            new ProductService(db), new BookingPackages(db), new StaffDirectory(db), new ClientDirectory(db),
            new RosterAccounts(db), new FinanceInvoices(db), gateway, sePay);
    }

    public static MerchandiseSkuService Inventory(MongoDbContext db, INotificationPublisher? notifications = null) =>
        new(db.Database, new SkuInvoiceQuery(db.Database), new LowStockNotifier(notifications ?? new NoOpNotificationPublisher()));

    public static StaffService Staff(MongoDbContext db, IStaffRateRevisionService revisions) =>
        new(db.Database, revisions, new ClientDirectory(db.Database),
            new StaffLogins(db.Database, new StaffDirectory(db.Database)));

    public static SettingsService Settings(MongoDbContext db) =>
        new(db.Database, new StripeOwnerQuery(db.Database), new ConfigurationManager { ["JwtSettings:Secret"] = "isolated-test-settings-only" });

    public static OwnerService Owners(MongoDbContext db) => new(db.Database, new FinanceStaff(db.Database));

    public static PayrollService Payroll(MongoDbContext context, IStaffRateRevisionService revisions)
    {
        var db = context.Database;
        return new PayrollService(db, revisions, new FinanceStaff(db), new PayrollSchedule(db), new FinanceInvoices(db),
            new BookingInvoices(db, new InvoicePayments(db, new FinanceInvoices(db))),
            new BookingPackages(db));
    }

    public static AccountingService Accounting(MongoDbContext context, ISettingsService settings,
        IOwnerService owners, IOwnerLoanService loans)
    {
        var db = context.Database;
        var staff = new FinanceStaff(db);
        var invoices = new FinanceInvoices(db);
        var catalog = new ProductService(db);
        var audit = new NoOpAuditLogger();
        var monthLock = new MonthLock(db);
        var kpi = new ReceptionistKpiService(db, settings, new StaffShiftService(db), staff, invoices,
            catalog, new PayrollSchedule(db), new StaffPayables(db), new ApprovedReviews(db));
        return new AccountingService(db, settings, owners, loans, audit,
            new ReimbursementNotifier(new NoOpNotificationPublisher()), Payroll(context, new StaffRateRevisionService(db)),
            kpi, staff, invoices, new CollectedPayments(db), catalog, new PayrollSummary(db, new PayrollSchedule(db)), new BonusService(db, audit, monthLock),
            new PartnerService(db), monthLock, new StaffKpiService(db, owners, new PayrollSummary(db, new PayrollSchedule(db)),
                staff, invoices, catalog, new ApprovedReviews(db)));
    }
}
