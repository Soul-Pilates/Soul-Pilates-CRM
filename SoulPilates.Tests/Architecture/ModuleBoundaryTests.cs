using SoulPilates.Modules.Equipment;
using SoulPilates.Modules.Equipment.Contracts;
using SoulPilates.Modules.Equipment.Presentation;
using SoulPilates.SharedKernel;

namespace SoulPilates.Tests.Architecture;

public class ModuleBoundaryTests
{
    [Fact]
    public void Equipment_only_exposes_its_contracts_controller_and_registration()
    {
        var exported = typeof(EquipmentModule).Assembly.GetExportedTypes();
        Assert.All(exported, type => Assert.True(
            type == typeof(EquipmentModule) || type == typeof(EquipmentController) ||
            type.Namespace == typeof(IEquipmentService).Namespace, type.FullName));
    }

    [Fact]
    public void Equipment_depends_only_on_shared_kernel_and_kernel_has_no_application_dependencies()
    {
        var kernel = typeof(BaseEntity).Assembly;
        var module = typeof(EquipmentModule).Assembly;
        Assert.DoesNotContain(kernel.GetReferencedAssemblies(), a => a.Name!.StartsWith("SoulPilates."));
        Assert.All(module.GetReferencedAssemblies().Where(a => a.Name!.StartsWith("SoulPilates.")),
            a => Assert.Equal(kernel.GetName().Name, a.Name));
    }
}
