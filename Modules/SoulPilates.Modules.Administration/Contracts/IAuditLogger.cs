using System.Threading;
using System.Threading.Tasks;

namespace SoulPilates.Modules.Administration.Contracts;

/// <summary>
/// P4-S04 — Write-side audit-trail contract.
///
/// Call sites invoke <see cref="LogAsync"/> after a successful business
/// write. The implementation captures actor / correlation-id / IP from the
/// ambient <c>HttpContext</c> (or substitutes "system" when none exists)
/// and persists a <c>AuditLog</c> row.
///
/// <para><strong>Contract guarantee:</strong> implementations MUST NOT
/// throw. Audit-storage failures are logged at Warning and silently
/// swallowed so the business transaction that called us is never
/// affected. This mirrors the <c>EmailService</c> SMTP-disabled-mode
/// pattern already established in the codebase.</para>
///
/// <para><strong>Before / After convention.</strong> Pass anonymous
/// objects with ONLY the fields that changed (UPDATE) or that exist
/// (CREATE / DELETE). The implementation serialises them to
/// <c>BsonDocument</c> at storage time.</para>
/// </summary>
public interface IAuditLogger
{
    /// <param name="action">Verb. e.g. <c>"CREATE"</c>, <c>"STATUS_CHANGE"</c>.</param>
    /// <param name="entityType">Logical type. e.g. <c>"Invoice"</c>.</param>
    /// <param name="entityId">Mongo ObjectId of the target entity.</param>
    /// <param name="entityLabel">Optional display hint (e.g. invoice number).</param>
    /// <param name="before">Anonymous object of changed-from values. Null for CREATE.</param>
    /// <param name="after">Anonymous object of changed-to values. Null for DELETE.</param>
    /// <param name="metadata">Optional structured side-channel data.</param>
    Task LogAsync(
        string action,
        string entityType,
        string entityId,
        string? entityLabel = null,
        object? before = null,
        object? after = null,
        object? metadata = null,
        CancellationToken ct = default);
}
