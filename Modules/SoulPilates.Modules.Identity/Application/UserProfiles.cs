using MongoDB.Driver;
using SoulPilates.Modules.Identity.Contracts;

namespace SoulPilates.Modules.Identity.Application;

internal sealed class UserProfiles(IMongoDatabase db) : IUserProfiles
{
    private readonly IMongoCollection<User> _users = db.GetCollection<User>("Users");
    private readonly IMongoCollection<DashboardLayout> _layouts = db.GetCollection<DashboardLayout>("DashboardLayouts");
    private readonly IMongoCollection<RoleModuleDefinition> _modules =
        db.GetCollection<RoleModuleDefinition>("RoleModuleDefinitions");

    public async Task<User?> FindAsync(string id) => await _users.Find(u => u.Id == id).FirstOrDefaultAsync();

    public Task<List<User>> ListAsync() => _users.Find(FilterDefinition<User>.Empty).ToListAsync();

    public Task<List<RoleModuleDefinition>> ModulesAsync() =>
        _modules.Find(FilterDefinition<RoleModuleDefinition>.Empty).ToListAsync();

    // An empty custom list denies all modules. Only null restores role defaults.
    public async Task<bool> SetAccessAsync(string id, List<string>? modules) =>
        (await _users.UpdateOneAsync(u => u.Id == id, Builders<User>.Update
            .Set(u => u.AllowedAdminModules, modules ?? new List<string>())
            .Set(u => u.UseCustomModuleAccess, modules != null))).MatchedCount > 0;

    public async Task<bool> RenameAsync(string id, string name) =>
        (await _users.UpdateOneAsync(u => u.Id == id, Builders<User>.Update.Set(u => u.Name, name))).MatchedCount > 0;

    public Task SetPasswordAsync(string id, string password) =>
        _users.UpdateOneAsync(u => u.Id == id, Builders<User>.Update.Set(u => u.PasswordHash, PasswordHasher.Hash(password)));

    public Task LinkAsync(string id, string staffId, string role) =>
        _users.UpdateOneAsync(u => u.Id == id, Builders<User>.Update.Set(u => u.StaffId, staffId).Set(u => u.Role, role));

    public async Task<DashboardLayout?> GetLayoutAsync(string id) =>
        await _layouts.Find(l => l.UserId == id).FirstOrDefaultAsync();

    public Task SaveLayoutAsync(string id, List<DashboardWidgetPlacement> placements) =>
        _layouts.UpdateOneAsync(l => l.UserId == id, Builders<DashboardLayout>.Update
            .Set(l => l.Widgets, placements).Set(l => l.UpdatedAt, DateTime.UtcNow)
            .SetOnInsert(l => l.UserId, id).SetOnInsert(l => l.CreatedAt, DateTime.UtcNow),
            new UpdateOptions { IsUpsert = true });
}
