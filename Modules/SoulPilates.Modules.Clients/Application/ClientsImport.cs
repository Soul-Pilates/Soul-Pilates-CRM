using MongoDB.Driver;
using SoulPilates.Modules.Clients.Contracts;

namespace SoulPilates.Modules.Clients.Application;

internal sealed class ClientsImport(IMongoDatabase db) : IClientsImport
{
    private readonly IMongoCollection<Client> _clients = db.GetCollection<Client>("Clients");

    public Task InsertClientAsync(Client item, CancellationToken ct) =>
        _clients.InsertOneAsync(item, cancellationToken: ct);

    public Task<long> CountClientsAsync(CancellationToken ct) =>
        _clients.CountDocumentsAsync(_ => true, cancellationToken: ct);

    public Task<List<Client>> ListClientsAsync(CancellationToken ct) =>
        _clients.Find(_ => true).ToListAsync(ct);

    public Task SplitPhoneAsync(string id, string countryCode, string nationalNumber, CancellationToken ct) =>
        _clients.UpdateOneAsync(c => c.Id == id, Builders<Client>.Update
            .Set(c => c.PhoneCountryCode, countryCode)
            .Set(c => c.PhoneNumber, nationalNumber)
            .Set(c => c.UpdatedAt, DateTime.UtcNow), cancellationToken: ct);

    public Task EnrichAsync(string id, string? email, string? phone, string? country, CancellationToken ct)
    {
        var fields = new List<UpdateDefinition<Client>>();
        if (email != null) fields.Add(Builders<Client>.Update.Set(c => c.Email, email));
        if (phone != null) fields.Add(Builders<Client>.Update.Set(c => c.PhoneNumber, phone));
        if (country != null) fields.Add(Builders<Client>.Update.Set(c => c.CountryOfOrigin, country));
        return fields.Count == 0 ? Task.CompletedTask
            : _clients.UpdateOneAsync(c => c.Id == id, Builders<Client>.Update.Combine(fields), cancellationToken: ct);
    }
}
