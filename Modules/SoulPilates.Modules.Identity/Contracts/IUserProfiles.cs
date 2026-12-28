namespace SoulPilates.Modules.Identity.Contracts;

public interface IUserProfiles
{
    Task<User?> FindAsync(string id);
    Task<List<User>> ListAsync();
    Task<List<RoleModuleDefinition>> ModulesAsync();
    Task<bool> SetAccessAsync(string id, List<string>? modules);
    Task<bool> RenameAsync(string id, string name);
    Task SetPasswordAsync(string id, string password);
    Task LinkAsync(string id, string staffId, string role);
    Task<DashboardLayout?> GetLayoutAsync(string id);
    Task SaveLayoutAsync(string id, List<DashboardWidgetPlacement> placements);
}
