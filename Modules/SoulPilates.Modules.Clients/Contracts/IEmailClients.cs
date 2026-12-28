namespace SoulPilates.Modules.Clients.Contracts;

public interface IEmailClients
{
    Task<List<Client>> BirthdaysAsync(int year, CancellationToken cancellationToken);
    Task MarkBirthdayAsync(string id, int year, CancellationToken cancellationToken);
    Task<List<Client>> VipCandidatesAsync(CancellationToken ct);
    Task MarkVipAsync(string id, string tier, CancellationToken ct);
    Task<Client?> GetAsync(string id, CancellationToken ct);
    Task SaveTokenAsync(string id, string token, CancellationToken ct);
    Task<bool> UnsubscribeAsync(string token, CancellationToken ct);
    Task MarkWinBackSentAsync(string id, DateTime nowUtc, CancellationToken ct);
}
