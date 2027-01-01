using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System;

namespace SoulPilates.Modules.Scheduling.Contracts;

/// <summary>
/// P4-S02 — A customer's request to be auto-promoted into a
/// <see cref="CalendarSession"/> when a spot opens.
///
/// <para>
/// Stored in its own <c>Waitlist</c> collection rather than denormalised
/// onto <see cref="CalendarSession"/> so the FIFO queue can be atomically
/// dequeued without read-then-write races. The
/// <c>(CalendarSessionId, Status, JoinedAt)</c> shape is the natural
/// index for the promotion query.
/// </para>
///
/// <para>
/// Lifecycle:
///   <list type="bullet">
///     <item><c>ACTIVE</c> — in the queue, awaiting promotion.</item>
///     <item><c>PROMOTED</c> — auto-converted to an <see cref="Attendance"/> when a slot opened.</item>
///     <item><c>EXPIRED</c> — the session started before promotion was possible.</item>
///     <item><c>CANCELLED</c> — customer left voluntarily, admin cancelled the whole session,
///         or a peer entry of the same customer was promoted (Q4-S02-3 cascade rule).</item>
///   </list>
/// </para>
/// </summary>
public class WaitlistEntry : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string CalendarSessionId { get; set; } = null!;

    [BsonRepresentation(BsonType.ObjectId)]
    public string ClientId { get; set; } = null!;

    // Denormalised for fast list rendering (admin + customer views) without joins.
    public string ClientName { get; set; } = "";
    public string? ClientPhone { get; set; }
    public string? ClientEmail { get; set; }

    /// <summary>FIFO ordering field. Also drives expiry comparisons.</summary>
    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;

    /// <summary>ACTIVE | PROMOTED | EXPIRED | CANCELLED</summary>
    public string Status { get; set; } = "ACTIVE";

    /// <summary>Set when <see cref="Status"/> flips to <c>PROMOTED</c>.</summary>
    public DateTime? PromotedAt { get; set; }

    /// <summary>References the <see cref="Attendance"/> created on promotion.</summary>
    [BsonRepresentation(BsonType.ObjectId)]
    public string? PromotedAttendanceId { get; set; }

    /// <summary>
    /// Customer's package at join time. Carried forward into the promoted
    /// <see cref="Attendance"/> so credit semantics match a regular
    /// <see cref="SoulPilates.Services.SchedulingService.ReserveSpotAsync"/>.
    /// </summary>
    [BsonRepresentation(BsonType.ObjectId)]
    public string? PackageInstanceId { get; set; }

    /// <summary>Optional goals note, mirroring <see cref="Attendance.Goals"/>.</summary>
    public string? Goals { get; set; }

    /// <summary>Optional equipment preference, mirroring <see cref="Attendance.EquipmentType"/>.</summary>
    public string? EquipmentType { get; set; }
}
