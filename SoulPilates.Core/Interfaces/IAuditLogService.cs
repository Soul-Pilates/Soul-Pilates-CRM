using SoulPilates.Core.Entities;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SoulPilates.Core.Interfaces;

/// <summary>
/// P4-S04 — Read-side queries powering the admin audit-log UI.
///
/// Companion to <see cref="IAuditLogger"/>. Separate interface so the
/// emission path doesn't accidentally take a dependency on the query path.
/// </summary>
public interface IAuditLogService
{
    /// <summary>Filterable paged feed for <c>/admin/audit-log</c>.</summary>
    Task<AuditLogPage> ListAsync(AuditLogQuery query, CancellationToken ct = default);

    /// <summary>Timeline for a single entity. Used by the future
    /// per-entity drawer (Q4-S04-5A phase-2 deferred).</summary>
    Task<IReadOnlyList<AuditLog>> GetEntityTimelineAsync(
        string entityType, string entityId, int limit = 100, CancellationToken ct = default);
}

/// <summary>Filter + paging parameters. All fields optional.</summary>
public sealed class AuditLogQuery
{
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
    public string? ActorUserId { get; set; }
    public string? Action { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}

public sealed class AuditLogPage
{
    public IReadOnlyList<AuditLog> Items { get; set; } = Array.Empty<AuditLog>();
    public long Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
}
