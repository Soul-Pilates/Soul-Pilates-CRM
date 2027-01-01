using SoulPilates.SharedKernel;
using MongoDB.Bson;
using System;

namespace SoulPilates.Modules.Administration.Contracts;

/// <summary>
/// P4-S04 — Immutable audit-trail row capturing "who changed what, when?".
///
/// Emitted by <c>IAuditLogger</c> at high-value service-layer call sites
/// (Invoice, Payment, Expense, OwnerDistribution, Bonus, OwnerLoan, Client PII).
/// Reads and authentication events are intentionally NOT recorded here — those
/// are GlitchTip / Serilog's domain (see P4-S10).
///
/// Stored in the <c>AuditLogs</c> collection. An 18-month TTL on
/// <see cref="Timestamp"/> keeps storage bounded; aligns with VAT retention
/// norms in the studio's jurisdiction.
///
/// <para><strong>Before/After convention.</strong> Only the fields that
/// changed are recorded. For CREATE events <see cref="Before"/> is null;
/// for DELETE events <see cref="After"/> is null. For UPDATE events both
/// sides carry only the keys whose value changed, keeping document sizes
/// modest at scale.</para>
/// </summary>
public class AuditLog : BaseEntity
{
    /// <summary>The user-id of whoever performed the action. "system" when
    /// emitted by a background worker or before authentication is wired.</summary>
    public string ActorUserId { get; set; } = "system";

    /// <summary>Display name copy, denormalised so the UI doesn't need a
    /// second lookup against Users.</summary>
    public string ActorName { get; set; } = "System";

    /// <summary>Optional role string at time of action (e.g. "Admin").</summary>
    public string? ActorRole { get; set; }

    /// <summary>Verb describing the operation. Examples:
    /// <c>CREATE</c>, <c>UPDATE</c>, <c>DELETE</c>, <c>STATUS_CHANGE</c>,
    /// <c>PAYMENT_RECEIVED</c>, <c>LOAN_REPAID</c>, <c>BONUS_AWARDED</c>.
    /// Free-text; callers SHOULD keep verbs consistent within an entity type.</summary>
    public string Action { get; set; } = "";

    /// <summary>Logical type, e.g. <c>"Invoice"</c>, <c>"Expense"</c>.</summary>
    public string EntityType { get; set; } = "";

    /// <summary>The entity's Mongo ObjectId string.</summary>
    public string EntityId { get; set; } = "";

    /// <summary>Human-readable hint (e.g. <c>"INV-2026-0123"</c>) so the
    /// admin UI can render the timeline without an N+1 fetch.</summary>
    public string? EntityLabel { get; set; }

    /// <summary>Sparse snapshot of the changed-from values. Null for CREATE.</summary>
    public BsonDocument? Before { get; set; }

    /// <summary>Sparse snapshot of the changed-to values. Null for DELETE.</summary>
    public BsonDocument? After { get; set; }

    /// <summary>Auxiliary structured payload — e.g. <c>{ reason: "refund" }</c>.</summary>
    public BsonDocument? Metadata { get; set; }

    /// <summary>Same request-id Serilog already correlates by; helps stitch
    /// the audit row to the structured log lines from the same HTTP request.</summary>
    public string? CorrelationId { get; set; }

    /// <summary>Caller IP. Null when emitted outside an HTTP context.</summary>
    public string? IpAddress { get; set; }

    /// <summary>Authoritative wall-clock for ordering and TTL retention.</summary>
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
