using SoulPilates.Core.Entities;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SoulPilates.Core.Interfaces;

public interface IClientService
{
    Task<IEnumerable<Client>> GetAllClientsAsync();
    Task<Client?> GetClientByIdAsync(string id);
    Task<IEnumerable<Client>> SearchClientsAsync(string query);
    Task<int> GetCheckedInCountAsync(string clientId);
    Task<System.Collections.Generic.Dictionary<string, int>> GetCheckedInCountsAsync();
    Task<System.Collections.Generic.Dictionary<string, System.DateTime>> GetLastVisitByClientAsync();
    Task<System.Collections.Generic.Dictionary<string, (int group, int mat, int priv)>> GetActiveCreditsByClientAsync();
    Task<Client> CreateClientAsync(Client client);
    Task UpdateClientAsync(string id, Client client);
    /// <summary>
    /// Set a client's email-subscription state via a targeted single-field update
    /// (RetentionRemindersOptedOut = !subscribed). Does not touch any other field.
    /// </summary>
    Task SetEmailSubscribedAsync(string id, bool subscribed);
    Task<Client?> FindByPhoneOrEmailAsync(string phone, string? email);
}
