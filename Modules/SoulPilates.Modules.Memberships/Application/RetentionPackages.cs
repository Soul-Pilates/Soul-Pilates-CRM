using MongoDB.Driver;
using SoulPilates.Modules.Memberships.Contracts;

namespace SoulPilates.Modules.Memberships.Application;

internal sealed class RetentionPackages(IMongoDatabase db) : IRetentionPackages
{
    private readonly IMongoCollection<ClientPackage> _packages = db.GetCollection<ClientPackage>("ClientPackages");

    public async IAsyncEnumerable<ClientPackage> EligibleAsync(int minimumCredits, string tag,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var filter = Builders<ClientPackage>.Filter.And(
            Builders<ClientPackage>.Filter.In(p => p.Status, new[] { "ACTIVE", "LOW_BALANCE" }),
            Builders<ClientPackage>.Filter.Gte(p => p.CreditsRemaining, minimumCredits),
            Builders<ClientPackage>.Filter.Not(Builders<ClientPackage>.Filter.AnyEq(p => p.RetentionRemindersSent, tag)));
        using var cursor = await _packages.Find(filter).ToCursorAsync(ct);
        while (await cursor.MoveNextAsync(ct))
            foreach (var package in cursor.Current)
                yield return package;
    }

    public Task TagSentAsync(string packageId, string tag, CancellationToken ct) =>
        _packages.UpdateOneAsync(p => p.Id == packageId,
            Builders<ClientPackage>.Update.Push(p => p.RetentionRemindersSent, tag), cancellationToken: ct);
}
