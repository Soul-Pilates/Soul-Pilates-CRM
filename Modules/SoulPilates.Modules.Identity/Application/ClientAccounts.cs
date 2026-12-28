using MongoDB.Driver;
using SoulPilates.Modules.Identity.Contracts;

namespace SoulPilates.Modules.Identity.Application;

internal sealed class ClientAccounts(IMongoDatabase db, ICustomerAuthService auth) : IClientAccounts
{
    private readonly IMongoCollection<CustomerAccount> _accounts = db.GetCollection<CustomerAccount>("CustomerAccounts");

    public async Task<ClientAccount?> GetAccountByClientIdAsync(string clientId) =>
        await auth.GetAccountByClientIdAsync(clientId) is { } account
            ? new ClientAccount(account.Email, account.EmailVerified) : null;

    public Task<ActivationInviteResult> SendActivationInvitesAsync(string clientId, bool resend) =>
        auth.SendActivationInvitesAsync(clientId, null, resend);

    public Task RequestPasswordResetAsync(string email) => auth.RequestPasswordResetAsync(email);

    public async Task<string?> ResolveUserNameAsync(string userId)
    {
        var name = await db.GetCollection<User>("Users").Find(u => u.Id == userId).Project(u => u.Name).FirstOrDefaultAsync();
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    /// <summary>
    /// Propagates a client's new email to its linked login account(s) so the
    /// customer can still sign in. Skips (leaves login email unchanged) if the
    /// new email is blank or already belongs to a DIFFERENT account, to avoid
    /// creating a duplicate-login conflict.
    /// </summary>
    public async Task SyncAccountEmailAsync(string clientId, string? newEmail)
    {
        if (string.IsNullOrWhiteSpace(newEmail)) return;
        var email = newEmail.Trim().ToLowerInvariant();

        var conflict = await _accounts.CountDocumentsAsync(
            a => a.Email == email && a.ClientId != clientId);
        if (conflict > 0) return;

        await _accounts.UpdateManyAsync(
            a => a.ClientId == clientId,
            Builders<CustomerAccount>.Update
                .Set(a => a.Email, email)
                .Set(a => a.UpdatedAt, DateTime.UtcNow));
    }
}
