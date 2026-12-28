using MongoDB.Bson.Serialization.Attributes;
using SoulPilates.SharedKernel;

namespace SoulPilates.Migration.Tracking;

/// <summary>
/// Sidecar audit row written by the Migration harness on a successful import.
/// Lets re-runs of the same CSV detect already-imported rows and skip them.
/// Lives outside the importing entity (no `ExternalKey` field on <see cref="BaseEntity"/>)
/// to keep the domain model unaware of the migration concern.
/// </summary>
internal sealed class MigrationImportLog : BaseEntity
{
    /// <summary>Mongo collection that the imported entity lives in (e.g. <c>"Clients"</c>).</summary>
    public string CollectionName { get; set; } = null!;

    /// <summary>
    /// Stable, importer-defined key uniquely identifying the source-row identity.
    /// Examples: <c>"client:sheet-row:0042"</c>, <c>"product:sheet:Reformer 10pack-PACKAGE"</c>.
    /// Convention: <c>"&lt;domain&gt;:&lt;source&gt;:&lt;natural-id&gt;"</c>, lowercase.
    /// </summary>
    [BsonElement("ExternalKey")]
    public string ExternalKey { get; set; } = null!;

    /// <summary>The Mongo <c>_id</c> of the entity that was created/updated for this row.</summary>
    public string EntityId { get; set; } = null!;

    /// <summary>Wall-clock time the import wrote the row, UTC.</summary>
    public DateTime ImportedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Optional human note written by the importer (e.g. "Replaced platform NONE").</summary>
    public string? Notes { get; set; }
}
