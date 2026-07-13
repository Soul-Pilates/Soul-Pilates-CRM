using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SoulPilates.Services;

/// <summary>
/// P4-S04 — Read-side queries over the <c>AuditLogs</c> collection. Powers
/// the <c>/admin/audit-log</c> page and the per-entity drawer (future).
/// </summary>
public sealed class AuditLogService : IAuditLogService
{
    private const int MaxPageSize = 200;

    private readonly IMongoCollection<AuditLog> _audits;

    public AuditLogService(MongoDbContext db)
    {
        _audits = db.GetCollection<AuditLog>("AuditLogs");
    }

    public async Task<AuditLogPage> ListAsync(AuditLogQuery query, CancellationToken ct = default)
    {
        var page = query.Page <= 0 ? 1 : query.Page;
        var pageSize = Math.Clamp(query.PageSize <= 0 ? 50 : query.PageSize, 1, MaxPageSize);

        var fb = Builders<AuditLog>.Filter;
        var filter = fb.Empty;

        if (!string.IsNullOrWhiteSpace(query.EntityType))
            filter &= fb.Eq(a => a.EntityType, query.EntityType);
        if (!string.IsNullOrWhiteSpace(query.EntityId))
            filter &= fb.Eq(a => a.EntityId, query.EntityId);
        if (!string.IsNullOrWhiteSpace(query.ActorUserId))
            filter &= fb.Eq(a => a.ActorUserId, query.ActorUserId);
        if (!string.IsNullOrWhiteSpace(query.Action))
            filter &= fb.Eq(a => a.Action, query.Action);
        if (query.From is { } from)
            filter &= fb.Gte(a => a.Timestamp, from);
        if (query.To is { } to)
            filter &= fb.Lte(a => a.Timestamp, to);

        // CountDocuments respects the filter and is the right call when
        // the user wants accurate pagination metadata. The collection has
        // a TTL so it stays bounded regardless of how chatty things get.
        var total = await _audits.CountDocumentsAsync(filter, cancellationToken: ct);

        var items = await _audits
            .Find(filter)
            .SortByDescending(a => a.Timestamp)
            .Skip((page - 1) * pageSize)
            .Limit(pageSize)
            .ToListAsync(ct);

        return new AuditLogPage
        {
            Items = items,
            Total = total,
            Page = page,
            PageSize = pageSize,
        };
    }

    public async Task<IReadOnlyList<AuditLog>> GetEntityTimelineAsync(
        string entityType, string entityId, int limit = 100, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(entityType) || string.IsNullOrWhiteSpace(entityId))
            return Array.Empty<AuditLog>();

        var clamped = Math.Clamp(limit <= 0 ? 100 : limit, 1, MaxPageSize);

        return await _audits
            .Find(a => a.EntityType == entityType && a.EntityId == entityId)
            .SortByDescending(a => a.Timestamp)
            .Limit(clamped)
            .ToListAsync(ct);
    }
}
