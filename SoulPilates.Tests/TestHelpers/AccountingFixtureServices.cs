using Microsoft.Extensions.Configuration;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Services;
using SoulPilates.Tests.TestHelpers;

namespace SoulPilates.Tests.Services;

internal static class AccountingFixtureServices
{
    public static MerchandiseSkuService Inventory(MongoDbContext db, INotificationPublisher? notifications = null) =>
        new(db.Database, new SkuInvoiceQuery(db), new LowStockNotifier(notifications ?? new NoOpNotificationPublisher()));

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
