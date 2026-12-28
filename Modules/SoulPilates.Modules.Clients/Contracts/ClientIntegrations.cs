namespace SoulPilates.Modules.Clients.Contracts;

public interface IClientCredits
{
    Task<Dictionary<string, (int group, int mat, int priv)>> GetActiveCreditsByClientAsync();
}

public interface IClientActivity
{
    Task<int> GetCheckedInCountAsync(string clientId);
    Task<Dictionary<string, int>> GetCheckedInCountsAsync();
    Task<Dictionary<string, DateTime>> GetLastVisitByClientAsync();
}

public interface IClientNotifier
{
    Task NotifyNewClientAsync(Client client);
}

public sealed record ClientAccount(string? Email, bool EmailVerified);

public interface IClientAccounts
{
    Task<ClientAccount?> GetAccountByClientIdAsync(string clientId);
    Task<ActivationInviteResult> SendActivationInvitesAsync(string clientId, bool resend);
    Task RequestPasswordResetAsync(string email);
    Task SyncAccountEmailAsync(string clientId, string? newEmail);
    Task<string?> ResolveUserNameAsync(string userId);
}
