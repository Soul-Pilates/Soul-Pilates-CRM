using MongoDB.Driver;
using SoulPilates.Modules.Identity.Contracts;

namespace SoulPilates.Modules.Identity.Application;

internal sealed class IdentityImport(IMongoDatabase db) : IIdentityImport
{
    private readonly IMongoCollection<User> _users = db.GetCollection<User>("Users");

    public Task InsertUserAsync(User item, CancellationToken ct) =>
        _users.InsertOneAsync(item, cancellationToken: ct);

    public Task<User?> FindByEmailAsync(string email, CancellationToken ct) =>
        _users.Find(u => u.Email == email).FirstOrDefaultAsync(ct)!;

    public Task<long> CountUsersAsync(string id, CancellationToken ct) =>
        _users.CountDocumentsAsync(x => x.StaffId == id, cancellationToken: ct);

    public Task ReassignUsersAsync(string oldId, string newId, CancellationToken ct) =>
        _users.UpdateManyAsync(x => x.StaffId == oldId,
            Builders<User>.Update.Set(x => x.StaffId, newId), cancellationToken: ct);
}
