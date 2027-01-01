using MongoDB.Driver;
using SoulPilates.Migration.Abstractions;

namespace SoulPilates.Migration.Maintenance;

// Only the explicit wipe command receives database-wide maintenance operations.
internal sealed class MongoMigrationMaintenance(IMongoDatabase db) : IMigrationMaintenance
{
    public Task<List<string>> ListCollectionsAsync(CancellationToken ct) =>
        db.ListCollectionNames(cancellationToken: ct).ToListAsync(ct);

    public Task DropAsync(string name, CancellationToken ct) => db.DropCollectionAsync(name, ct);
}
