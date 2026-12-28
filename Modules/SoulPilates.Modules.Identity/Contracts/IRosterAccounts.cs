namespace SoulPilates.Modules.Identity.Contracts;

public interface IRosterAccounts
{
    Task<List<string>> GetRegisteredAsync(List<string> clientIds);
}
