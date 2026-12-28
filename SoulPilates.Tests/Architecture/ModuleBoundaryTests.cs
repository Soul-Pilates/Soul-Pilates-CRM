using SoulPilates.Modules.Notifications;
using SoulPilates.Modules.Reporting;
using SoulPilates.Modules.Identity;
using SoulPilates.Modules.Staff;
using SoulPilates.Modules.Clients;
using SoulPilates.Modules.Marketing;
using SoulPilates.Modules.Payroll;
using SoulPilates.Modules.Accounting;
using SoulPilates.Modules.Billing;
using SoulPilates.Modules.Payments;
using SoulPilates.Modules.Memberships;
using SoulPilates.Modules.Scheduling;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Modules.Administration;
using SoulPilates.Modules.Catalog;
using SoulPilates.Modules.Equipment;
using SoulPilates.Modules.Media;
using SoulPilates.Modules.StudioRentals;
using SoulPilates.SharedKernel;

namespace SoulPilates.Tests.Architecture;

public class ModuleBoundaryTests
{
    [Fact]
    public void Kernel_has_no_application_dependencies() =>
        Assert.DoesNotContain(typeof(BaseEntity).Assembly.GetReferencedAssemblies(),
            a => a.Name!.StartsWith("SoulPilates."));

    [Fact]
    public void Core_does_not_depend_on_business_modules() =>
        Assert.DoesNotContain(typeof(SoulPilates.Core.Configuration.MongoDbSettings).Assembly.GetReferencedAssemblies(),
            a => a.Name!.StartsWith("SoulPilates.Modules."));

    [Theory]
    [InlineData(typeof(PaymentsModule), "SoulPilates.SharedKernel",
        "SoulPilates.Modules.Billing", "SoulPilates.Modules.Memberships", "SoulPilates.Modules.Scheduling", "SoulPilates.Modules.Clients", "SoulPilates.Modules.Staff", "SoulPilates.Modules.Catalog", "SoulPilates.Modules.Identity", "SoulPilates.Modules.Administration")]
    [InlineData(typeof(BillingModule), "SoulPilates.Modules.Clients", "SoulPilates.Modules.Memberships", "SoulPilates.Modules.Administration", "SoulPilates.SharedKernel", "SoulPilates.Modules.Catalog")]
    [InlineData(typeof(MembershipsModule), "SoulPilates.SharedKernel", "SoulPilates.Modules.Clients", "SoulPilates.Modules.Catalog", "SoulPilates.Modules.Administration")]
    [InlineData(typeof(SchedulingModule), "SoulPilates.SharedKernel", "SoulPilates.Modules.Billing", "SoulPilates.Modules.Memberships", "SoulPilates.Modules.Clients", "SoulPilates.Modules.Staff", "SoulPilates.Modules.Identity", "SoulPilates.Modules.Administration", "SoulPilates.Modules.Catalog")]
    [InlineData(typeof(MarketingModule), "SoulPilates.SharedKernel",
        "SoulPilates.Modules.Staff", "SoulPilates.Modules.Media", "SoulPilates.Modules.Administration", "SoulPilates.Modules.Catalog", "SoulPilates.Modules.Billing", "SoulPilates.Modules.Identity", "SoulPilates.Modules.Scheduling")]
    [InlineData(typeof(NotificationsModule), "SoulPilates.SharedKernel",
        "SoulPilates.Modules.Administration", "SoulPilates.Modules.Catalog", "SoulPilates.Modules.Identity", "SoulPilates.Modules.Clients", "SoulPilates.Modules.Staff", "SoulPilates.Modules.Memberships", "SoulPilates.Modules.Scheduling", "SoulPilates.Modules.Billing", "SoulPilates.Modules.Accounting")]
    [InlineData(typeof(ReportingModule), "SoulPilates.SharedKernel", "SoulPilates.Modules.Administration",
        "SoulPilates.Modules.Catalog", "SoulPilates.Modules.Clients", "SoulPilates.Modules.Memberships", "SoulPilates.Modules.Scheduling", "SoulPilates.Modules.Billing", "SoulPilates.Modules.Payroll", "SoulPilates.Modules.Accounting")]
    [InlineData(typeof(PayrollModule), "SoulPilates.SharedKernel",
        "SoulPilates.Modules.Staff", "SoulPilates.Modules.Scheduling", "SoulPilates.Modules.Billing", "SoulPilates.Modules.Memberships", "SoulPilates.Modules.Catalog", "SoulPilates.Modules.Administration", "SoulPilates.Modules.Clients", "SoulPilates.Modules.Marketing")]
    [InlineData(typeof(AccountingModule), "SoulPilates.SharedKernel",
        "SoulPilates.Modules.Staff", "SoulPilates.Modules.Payroll", "SoulPilates.Modules.Billing", "SoulPilates.Modules.Payments", "SoulPilates.Modules.Catalog", "SoulPilates.Modules.Administration", "SoulPilates.Modules.Marketing")]
    [InlineData(typeof(ClientsModule), "SoulPilates.SharedKernel", "SoulPilates.Modules.Administration")]
    [InlineData(typeof(StaffModule), "SoulPilates.SharedKernel", "SoulPilates.Modules.Administration", "SoulPilates.Modules.Clients")]
    [InlineData(typeof(IdentityModule), "SoulPilates.SharedKernel", "SoulPilates.Modules.Administration", "SoulPilates.Modules.Clients", "SoulPilates.Modules.Staff")]
    [InlineData(typeof(EquipmentModule), "SoulPilates.SharedKernel")]
    [InlineData(typeof(AdministrationModule), "SoulPilates.SharedKernel")]
    [InlineData(typeof(CatalogModule), "SoulPilates.SharedKernel", "SoulPilates.Modules.Administration")]
    [InlineData(typeof(MediaModule), "SoulPilates.Modules.Scheduling", "SoulPilates.Modules.Staff", "SoulPilates.Modules.Equipment")]
    [InlineData(typeof(StudioRentalsModule), "SoulPilates.Modules.Billing", "SoulPilates.Modules.Memberships", "SoulPilates.Modules.Scheduling", "SoulPilates.Modules.Staff", "SoulPilates.Modules.Administration", "SoulPilates.Modules.Catalog")]
    public void Modules_only_expose_contracts_controllers_and_registration_and_use_approved_dependencies(
        Type registration, params string[] allowed)
    {
        var assembly = registration.Assembly;
        var contracts = registration.Namespace + ".Contracts";
        Assert.All(assembly.GetExportedTypes(), type => Assert.True(
            type == registration || type.Namespace == contracts ||
            (type.Namespace == registration.Namespace + ".Presentation" && type.IsSubclassOf(typeof(ControllerBase))),
            type.FullName));
        Assert.All(assembly.GetReferencedAssemblies().Where(a => a.Name!.StartsWith("SoulPilates.")),
            a => Assert.Contains(a.Name!, allowed));
    }
}
