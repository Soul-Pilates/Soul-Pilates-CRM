namespace SoulPilates.Modules.Identity.Contracts;

public class SetModulesRequest
{
    public List<string> AllowedAdminModules { get; set; } = new();
}
