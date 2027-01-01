namespace SoulPilates.Modules.Clients.Contracts;

public interface IClientsImport
{
    Task InsertClientAsync(Client item, CancellationToken ct);
    Task<long> CountClientsAsync(CancellationToken ct);
    Task<List<Client>> ListClientsAsync(CancellationToken ct);
    Task SplitPhoneAsync(string id, string countryCode, string nationalNumber, CancellationToken ct);
    Task EnrichAsync(string id, string? email, string? phone, string? country, CancellationToken ct);
}
