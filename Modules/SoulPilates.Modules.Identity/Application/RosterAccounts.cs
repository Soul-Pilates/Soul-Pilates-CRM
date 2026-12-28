using MongoDB.Driver;
using SoulPilates.Modules.Identity.Contracts;

namespace SoulPilates.Modules.Identity.Application;

internal sealed class RosterAccounts(IMongoDatabase db) : IRosterAccounts
{
    public Task<List<string>> GetRegisteredAsync(List<string> clientIds) =>
        db.GetCollection<CustomerAccount>("CustomerAccounts")
            .Find(a => clientIds.Contains(a.ClientId)).Project(a => a.ClientId).ToListAsync();
}
