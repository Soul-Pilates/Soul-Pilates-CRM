namespace SoulPilates.Modules.Identity.Contracts;

public interface IRosterAccounts
{
    Task<bool> ExistsAsync(string clientId);
    Task<List<string>> GetRegisteredAsync(List<string> clientIds);
}
