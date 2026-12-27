using SoulPilates.Modules.Administration.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SoulPilates.Modules.Administration.Presentation;

/// <summary>
/// P4-S04 — Read-only audit-trail endpoints powering <c>/admin/audit-log</c>
/// and the future per-entity drawer. Admin / Manager only.
/// </summary>
[ApiController]
[Route("api/admin/audit-log")]
[Authorize(Roles = "Admin,Manager")]
public class AuditLogController : ControllerBase
{
    private readonly IAuditLogService _service;

    public AuditLogController(IAuditLogService service)
    {
        _service = service;
    }

    /// <summary>Paginated, filterable feed.</summary>
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? entityType,
        [FromQuery] string? entityId,
        [FromQuery] string? actorUserId,
        [FromQuery] string? action,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken ct = default)
    {
        var query = new AuditLogQuery
        {
            EntityType = entityType,
            EntityId = entityId,
            ActorUserId = actorUserId,
            Action = action,
            From = from,
            To = to,
            Page = page,
            PageSize = pageSize,
        };
        var result = await _service.ListAsync(query, ct);
        return Ok(new
        {
            items = result.Items.Select(ToDto).ToArray(),
            total = result.Total,
            page = result.Page,
            pageSize = result.PageSize,
        });
    }

    /// <summary>Per-entity timeline. Designed for future entity-detail drawers.</summary>
    [HttpGet("entity/{entityType}/{entityId}")]
    public async Task<IActionResult> EntityTimeline(
        string entityType, string entityId,
        [FromQuery] int limit = 100,
        CancellationToken ct = default)
    {
        var events = await _service.GetEntityTimelineAsync(entityType, entityId, limit, ct);
        return Ok(events.Select(ToDto).ToArray());
    }

    // ── DTO projection ──────────────────────────────────────────────
    //
    // System.Text.Json can't serialise MongoDB.Bson.BsonDocument: its property
    // getters like IsBoolean/IsString/AsBoolean throw InvalidCastException
    // whenever the underlying value isn't of that exact wire type, and STJ
    // reflects over every public property by default. We convert each BSON
    // sidecar to MongoDB's own Relaxed Extended JSON (numbers stay as JSON
    // numbers, dates as ISO-8601 strings) and ship a plain object to the wire.
    // The frontend already treats Before/After as opaque JSON for diff display.

    private static object ToDto(AuditLog log) => new
    {
        id = log.Id,
        createdAt = log.CreatedAt,
        actorUserId = log.ActorUserId,
        actorName = log.ActorName,
        actorRole = log.ActorRole,
        action = log.Action,
        entityType = log.EntityType,
        entityId = log.EntityId,
        entityLabel = log.EntityLabel,
        before = BsonToObject(log.Before),
        after = BsonToObject(log.After),
        metadata = BsonToObject(log.Metadata),
        correlationId = log.CorrelationId,
        ipAddress = log.IpAddress,
        timestamp = log.Timestamp,
    };

    /// <summary>
    /// Converts a BsonDocument to a JSON-safe nested IDictionary/IList tree.
    /// Falls back to ToString() if anything misbehaves so a single malformed
    /// row can't take down the whole page.
    /// </summary>
    private static object? BsonToObject(BsonDocument? doc)
    {
        if (doc is null) return null;
        try
        {
            // Relaxed Extended JSON keeps numbers/dates as native JSON; this is
            // what we want for a UI diff viewer. Strict mode would emit
            // {"$numberInt":"1"} which makes diffs uglier.
            var settings = new JsonWriterSettings { OutputMode = JsonOutputMode.RelaxedExtendedJson };
            var json = doc.ToJson(settings);
            // Re-parse so the response is a real JSON object, not a string.
            using var jdoc = System.Text.Json.JsonDocument.Parse(json);
            return jdoc.RootElement.Clone();
        }
        catch
        {
            return doc.ToString();
        }
    }
}
