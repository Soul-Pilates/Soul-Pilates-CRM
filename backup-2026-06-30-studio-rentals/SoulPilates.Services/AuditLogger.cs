using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using System;
using System.Diagnostics;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace SoulPilates.Services;

/// <summary>
/// P4-S04 — Default <see cref="IAuditLogger"/> implementation.
///
/// Captures actor / correlation-id / IP from the ambient <c>HttpContext</c>
/// when present; otherwise falls back to the "system" actor (background
/// workers, hosted services, tests).
///
/// Indexes are created on first use:
/// <list type="bullet">
///   <item><c>(EntityType, EntityId, Timestamp desc)</c> for entity timelines.</item>
///   <item><c>(Timestamp desc)</c> for the global feed.</item>
///   <item><c>(ActorUserId, Timestamp desc)</c> for "what did admin X do?".</item>
///   <item>A TTL on <c>Timestamp</c> with an 18-month expiry (Q4-S04-4A).</item>
/// </list>
///
/// <para><strong>Non-throwing contract.</strong> Any storage failure is
/// caught, logged at Warning, and discarded. The business transaction
/// that called us is never affected. This mirrors <c>EmailService</c>'s
/// SMTP-disabled-mode pattern.</para>
/// </summary>
public sealed class AuditLogger : IAuditLogger
{
    private static readonly TimeSpan RetentionWindow = TimeSpan.FromDays(548); // ~18 months.

    private readonly IMongoCollection<AuditLog> _audits;
    private readonly IHttpContextAccessor? _http;
    private readonly ILogger<AuditLogger> _logger;

    public AuditLogger(
        MongoDbContext db,
        ILogger<AuditLogger> logger,
        IHttpContextAccessor? httpContextAccessor = null)
    {
        _audits = db.GetCollection<AuditLog>("AuditLogs");
        _http = httpContextAccessor;
        _logger = logger;

        TryEnsureIndexes();
    }

    public async Task LogAsync(
        string action,
        string entityType,
        string entityId,
        string? entityLabel = null,
        object? before = null,
        object? after = null,
        object? metadata = null,
        CancellationToken ct = default)
    {
        // Defensive: empty action / entityType is almost certainly a caller bug;
        // dropping the event is preferable to writing a row that can't be filtered.
        if (string.IsNullOrWhiteSpace(action) ||
            string.IsNullOrWhiteSpace(entityType) ||
            string.IsNullOrWhiteSpace(entityId))
        {
            _logger.LogDebug(
                "Audit emission skipped: missing action/entityType/entityId (action='{Action}', entityType='{EntityType}', entityId='{EntityId}').",
                action, entityType, entityId);
            return;
        }

        try
        {
            var ctx = _http?.HttpContext;
            var (userId, name, role) = ResolveActor(ctx);

            var row = new AuditLog
            {
                ActorUserId = userId,
                ActorName = name,
                ActorRole = role,
                Action = action,
                EntityType = entityType,
                EntityId = entityId,
                EntityLabel = entityLabel,
                Before = ToBson(before),
                After = ToBson(after),
                Metadata = ToBson(metadata),
                CorrelationId = ResolveCorrelationId(ctx),
                IpAddress = ctx?.Connection?.RemoteIpAddress?.ToString(),
                Timestamp = DateTime.UtcNow,
            };

            await _audits.InsertOneAsync(row, cancellationToken: ct);
        }
        catch (Exception ex)
        {
            // Non-throwing contract. Surface at Warning so we don't silently
            // lose visibility, but keep the caller's transaction going.
            _logger.LogWarning(ex,
                "Audit emission failed (action={Action}, entityType={EntityType}, entityId={EntityId}). Continuing.",
                action, entityType, entityId);
        }
    }

    // ── Helpers ────────────────────────────────────────────────────────

    private static (string UserId, string Name, string? Role) ResolveActor(HttpContext? ctx)
    {
        if (ctx?.User?.Identity?.IsAuthenticated == true)
        {
            var userId = ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                      ?? ctx.User.FindFirst("sub")?.Value
                      ?? "unknown";
            var name = ctx.User.FindFirst(ClaimTypes.Name)?.Value
                    ?? ctx.User.FindFirst("name")?.Value
                    ?? ctx.User.FindFirst(ClaimTypes.Email)?.Value
                    ?? userId;
            var role = ctx.User.FindFirst(ClaimTypes.Role)?.Value
                    ?? ctx.User.FindFirst("role")?.Value;
            return (userId, name, role);
        }
        return ("system", "System", null);
    }

    private static string? ResolveCorrelationId(HttpContext? ctx)
    {
        var fromActivity = Activity.Current?.Id;
        if (!string.IsNullOrWhiteSpace(fromActivity)) return fromActivity;
        return ctx?.TraceIdentifier;
    }

    /// <summary>Serialise a free-form anonymous object to <c>BsonDocument</c>
    /// using the driver's standard mapper. Null in → null out.</summary>
    private static BsonDocument? ToBson(object? payload)
    {
        if (payload is null) return null;
        try
        {
            return payload.ToBsonDocument();
        }
        catch
        {
            // If something exotic can't be serialised (e.g. a closure capturing
            // a non-serialisable type), don't take the whole audit row down — we
            // store a textual fallback so the entry is at least useful.
            return new BsonDocument("_raw", payload.ToString() ?? "");
        }
    }

    private void TryEnsureIndexes()
    {
        try
        {
            var keys = Builders<AuditLog>.IndexKeys;

            _audits.Indexes.CreateMany(new[]
            {
                new CreateIndexModel<AuditLog>(
                    keys.Ascending(a => a.EntityType)
                        .Ascending(a => a.EntityId)
                        .Descending(a => a.Timestamp),
                    new CreateIndexOptions { Name = "ix_entity_timeline" }),
                new CreateIndexModel<AuditLog>(
                    keys.Descending(a => a.Timestamp),
                    new CreateIndexOptions { Name = "ix_global_timeline" }),
                new CreateIndexModel<AuditLog>(
                    keys.Ascending(a => a.ActorUserId)
                        .Descending(a => a.Timestamp),
                    new CreateIndexOptions { Name = "ix_actor_timeline" }),
                new CreateIndexModel<AuditLog>(
                    keys.Ascending(a => a.Timestamp),
                    new CreateIndexOptions
                    {
                        Name = "ttl_18mo",
                        ExpireAfter = RetentionWindow,
                    }),
            });
        }
        catch (Exception ex)
        {
            // Non-fatal: queries still work, retention is the only thing that suffers.
            _logger.LogWarning(ex,
                "Could not ensure indexes on AuditLogs. Audit queries still work but retention TTL may be missing.");
        }
    }
}
