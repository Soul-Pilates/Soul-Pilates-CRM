using MongoDB.Driver;
using SoulPilates.Modules.Clients.Contracts;

namespace SoulPilates.Modules.Clients.Application;

internal sealed class EmailClients(IMongoDatabase db) : IEmailClients
{
    private readonly IMongoCollection<Client> _clients = db.GetCollection<Client>("Clients");

    public Task<List<Client>> BirthdaysAsync(int year, CancellationToken cancellationToken) =>
        _clients.Find(Builders<Client>.Filter.And(
            Builders<Client>.Filter.Ne(c => c.DateOfBirth, null),
            Builders<Client>.Filter.Ne(c => c.Email, null),
            Builders<Client>.Filter.Or(
                Builders<Client>.Filter.Eq(c => c.LastBirthdayEmailSentYear, null),
                Builders<Client>.Filter.Ne(c => c.LastBirthdayEmailSentYear, year)),
            Builders<Client>.Filter.Eq(c => c.IsStudioRentalProfile, false)
        )).ToListAsync(cancellationToken);

    public Task MarkBirthdayAsync(string id, int year, CancellationToken cancellationToken) =>
        _clients.UpdateOneAsync(
            Builders<Client>.Filter.Eq(x => x.Id, id),
            Builders<Client>.Update.Set(x => x.LastBirthdayEmailSentYear, year),
            cancellationToken: cancellationToken);

    public Task<List<Client>> VipCandidatesAsync(CancellationToken ct) =>
        _clients.Find(Builders<Client>.Filter.And(
            Builders<Client>.Filter.Ne(c => c.Email, null),
            Builders<Client>.Filter.Eq(c => c.IsStudioRentalProfile, false)
        )).ToListAsync(ct);

    public Task MarkVipAsync(string id, string tier, CancellationToken ct) =>
        _clients.UpdateOneAsync(
            Builders<Client>.Filter.Eq(x => x.Id, id),
            Builders<Client>.Update.Set(x => x.VipTierNotified, tier),
            cancellationToken: ct);

    public async Task<Client?> GetAsync(string id, CancellationToken ct) =>
        await _clients.Find(c => c.Id == id).FirstOrDefaultAsync(ct);

    public Task SaveTokenAsync(string id, string token, CancellationToken ct) =>
        _clients.UpdateOneAsync(c => c.Id == id,
            Builders<Client>.Update.Set(c => c.UnsubscribeToken, token), cancellationToken: ct);

    public async Task<bool> UnsubscribeAsync(string token, CancellationToken ct) =>
        (await _clients.UpdateOneAsync(c => c.UnsubscribeToken == token,
            Builders<Client>.Update.Set(c => c.RetentionRemindersOptedOut, true), cancellationToken: ct)).MatchedCount > 0;

    public Task MarkWinBackSentAsync(string id, DateTime nowUtc, CancellationToken ct) =>
        _clients.UpdateOneAsync(c => c.Id == id,
            Builders<Client>.Update.Set(c => c.WinBackEmailSentAt, nowUtc), cancellationToken: ct);
}
