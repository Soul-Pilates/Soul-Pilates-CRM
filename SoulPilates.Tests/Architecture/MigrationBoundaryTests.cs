using SoulPilates.Migration.Abstractions;
using Cli = SoulPilates.Migration.Program;

namespace SoulPilates.Tests.Architecture;

public class MigrationBoundaryTests
{
    [Fact]
    public void Commands_only_receive_module_contracts_and_cli_abstractions()
    {
        var assembly = typeof(Cli).Assembly;
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(),
            reference => reference.Name is "SoulPilates.API" or "SoulPilates.Services");
        var commands = assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(IMigrationCommand).IsAssignableFrom(t)).ToList();
        Assert.NotEmpty(commands);
        foreach (var command in commands)
        {
            foreach (var parameter in Assert.Single(command.GetConstructors()).GetParameters())
            {
                var type = parameter.ParameterType;
                if (type == typeof(string)) continue;
                Assert.True(type.IsInterface, $"{command.Name} depends on {type.FullName}");
                if (type.Assembly == assembly)
                {
                    Assert.Contains(type.Namespace, new[] { "SoulPilates.Migration.Tracking", "SoulPilates.Migration.Abstractions" });
                    continue;
                }
                Assert.StartsWith("SoulPilates.Modules.", type.Namespace);
                Assert.EndsWith(".Contracts", type.Namespace);
            }
        }
    }
}
