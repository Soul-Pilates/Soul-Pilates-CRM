namespace SoulPilates.Modules.Clients.Contracts;

// Profile synchronization for existing account and rental workflows. These inserts
// intentionally skip the manual CRM creation notification.
public interface IClientDirectory
{
    Task<List<Client>> ListByIdsAsync(IEnumerable<string> ids);
    Task<List<string?>> FindIdsByNameAsync(string pattern);
    Task AdjustLifetimeValueAsync(string id, decimal amount);
    Task<Client?> GetByIdAsync(string id);
    Task ResetWinBackAsync(string clientId);
    Task<Client?> FindByPhoneAsync(string phone, string? countryCode);
    Task<Client?> FindByEmailAsync(string email);
    Task InsertAsync(Client client);
    Task<List<Client>> ListForInvitesAsync();
    Task UpdateProfileAsync(string clientId, string fullName, string? phone, string? country);
    Task ApplyOnboardingAsync(string clientId, DateTime? dateOfBirth, string? medicalHistory, string? referralSource);
    Task<string?> EnsureRentalProfileAsync(string? linkedId, string? staffId, string name, string? email, string? phone);
}
