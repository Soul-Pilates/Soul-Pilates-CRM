using MongoDB.Driver;

namespace SoulPilates.Migration.Tracking;

/// <summary>
/// Mongo-backed implementation of <see cref="IMigrationImportTracker"/>. Lives in the
/// Migration project (not Services) because no other host needs it.
/// </summary>
internal sealed class MongoMigrationImportTracker : IMigrationImportTracker
{
    private readonly IMongoCollection<MigrationImportLog> _logs;

    public MongoMigrationImportTracker(IMongoDatabase db)
    {
        _logs = db.GetCollection<MigrationImportLog>("MigrationImportLog");
    }

    public Task<long> CountAsync(CancellationToken ct) =>
        _logs.CountDocumentsAsync(_ => true, cancellationToken: ct);

    public Task<List<MigrationImportLog>> ForCollectionAsync(string collection, CancellationToken ct) =>
        _logs.Find(l => l.CollectionName == collection).ToListAsync(ct);

    public Task<List<MigrationImportLog>> WithPrefixAsync(string prefix, CancellationToken ct) =>
        _logs.Find(l => l.ExternalKey.StartsWith(prefix)).ToListAsync(ct);

    public Task<MigrationImportLog?> FindAsync(string collectionName, string externalKey, CancellationToken ct = default)
    {
        var filter = Builders<MigrationImportLog>.Filter.And(
            Builders<MigrationImportLog>.Filter.Eq(l => l.CollectionName, collectionName),
            Builders<MigrationImportLog>.Filter.Eq(l => l.ExternalKey, externalKey));

        return _logs.Find(filter).FirstOrDefaultAsync(ct)!;
    }

    public async Task<MigrationImportLog> RecordAsync(
        string collectionName,
        string externalKey,
        string entityId,
        string? notes = null,
        CancellationToken ct = default)
    {
        var log = new MigrationImportLog
        {
            CollectionName = collectionName,
            ExternalKey = externalKey,
            EntityId = entityId,
            ImportedAt = DateTime.UtcNow,
            Notes = notes,
        };

        await _logs.InsertOneAsync(log, cancellationToken: ct);
        return log;
    }
}
