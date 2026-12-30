using Microsoft.Extensions.Configuration;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Services;
using SoulPilates.Tests.TestHelpers;

namespace SoulPilates.Tests.Services;

internal static class AccountingFixtureServices
{
    public static SettingsService Settings(MongoDbContext db) =>
        new(db, new ConfigurationManager { ["JwtSettings:Secret"] = "isolated-test-settings-only" });

    public static AccountingService Accounting(MongoDbContext db, ISettingsService settings,
        IOwnerService owners, IOwnerLoanService loans) =>
        new(db, settings, owners, loans, new NoOpAuditLogger(), new NoOpNotificationPublisher(),
            new PayrollService(db, new StaffRateRevisionService(db)),
            new ReceptionistKpiService(db, settings, new StaffShiftService(db)), new StaffKpiService(db, owners));
}
