using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Migration.Tracking;

/// <summary>
/// Mongo-backed implementation of <see cref="IMigrationImportTracker"/>. Lives in the
/// Migration project (not Services) because no other host needs it.
/// </summary>
internal sealed class MongoMigrationImportTracker : IMigrationImportTracker
{
    private readonly IMongoCollection<MigrationImportLog> _logs;

    public MongoMigrationImportTracker(MongoDbContext db)
    {
        _logs = db.GetCollection<MigrationImportLog>("MigrationImportLog");
    }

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
