namespace SoulPilates.Migration.Tracking;

/// <summary>
/// Tracks successful importer writes so subsequent runs of the same CSV can skip
/// rows already imported. Keyed by <c>(CollectionName, ExternalKey)</c>.
/// </summary>
internal interface IMigrationImportTracker
{
    Task<long> CountAsync(CancellationToken ct);
    Task<List<MigrationImportLog>> ForCollectionAsync(string collection, CancellationToken ct);
    Task<List<MigrationImportLog>> WithPrefixAsync(string prefix, CancellationToken ct);

    /// <summary>Returns the existing <see cref="MigrationImportLog"/> for this key, or null if none.</summary>
    Task<MigrationImportLog?> FindAsync(string collectionName, string externalKey, CancellationToken ct = default);

    /// <summary>
    /// Records a successful import. Safe to call after the entity has already been written
    /// to its native collection. Returns the persisted log entry.
    /// </summary>
    Task<MigrationImportLog> RecordAsync(
        string collectionName,
        string externalKey,
        string entityId,
        string? notes = null,
        CancellationToken ct = default);
}
