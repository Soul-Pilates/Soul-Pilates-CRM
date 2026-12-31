using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System;

namespace SoulPilates.Modules.Memberships.Contracts;

public class PackageLedgerLog : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string PackageInstanceId { get; set; } = null!;

    public string ActionType { get; set; } = "DEDUCTION"; // "PROVISION", "DEDUCTION", "REFUND", "EXPIRY_ADJUSTMENT", "MANUAL_ADJUSTMENT"
    public int Amount { get; set; } // +1, -1

    /// <summary>
    /// Reference to the attendance that caused this ledger entry.
    /// May be a MongoDB ObjectId string, or a descriptive reference like
    /// <c>"pos-walkin-{sessionId}"</c> when the attendance hasn't been
    /// created yet at deduction time. Not constrained to ObjectId format.
    /// </summary>
    public string? ReferenceAttendanceId { get; set; }

    public DateTime Timestamp { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Optional human-readable note. Used by the migration importers to mark synthetic
    /// (no-attendance-link) entries created from sheet rows: <c>"Migrated from sheet
    /// — no per-class attendance link"</c>.
    /// </summary>
    public string? Notes { get; set; }
}
