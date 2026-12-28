using SoulPilates.Modules.Identity;
using SoulPilates.Modules.Staff;
using SoulPilates.Modules.Clients;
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

    [Theory]
    [InlineData(typeof(ClientsModule), "SoulPilates.SharedKernel", "SoulPilates.Modules.Administration")]
    [InlineData(typeof(StaffModule), "SoulPilates.SharedKernel", "SoulPilates.Modules.Administration", "SoulPilates.Modules.Clients")]
    [InlineData(typeof(IdentityModule), "SoulPilates.SharedKernel", "SoulPilates.Modules.Administration", "SoulPilates.Modules.Clients", "SoulPilates.Modules.Staff")]
    [InlineData(typeof(EquipmentModule), "SoulPilates.SharedKernel")]
    [InlineData(typeof(AdministrationModule), "SoulPilates.SharedKernel")]
    [InlineData(typeof(CatalogModule), "SoulPilates.SharedKernel", "SoulPilates.Modules.Administration")]
    [InlineData(typeof(MediaModule), "SoulPilates.Modules.Equipment")]
    [InlineData(typeof(StudioRentalsModule), "SoulPilates.Modules.Staff", "SoulPilates.Modules.Administration", "SoulPilates.Modules.Catalog")]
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
