namespace SoulPilates.Modules.Identity.Contracts;

public interface IIdentityImport
{
    Task InsertUserAsync(User item, CancellationToken ct);
    Task<User?> FindByEmailAsync(string email, CancellationToken ct);
    Task<long> CountUsersAsync(string id, CancellationToken ct);
    Task ReassignUsersAsync(string oldId, string newId, CancellationToken ct);
}
