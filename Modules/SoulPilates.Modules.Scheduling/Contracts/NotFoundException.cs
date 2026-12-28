namespace SoulPilates.Modules.Scheduling.Contracts;

/// <summary>
/// Thrown when a service is asked to operate on an entity by ID that doesn't
/// exist (or — equivalently for security — exists but the caller has no read
/// access at all).
///
/// **Maps to HTTP 404 Not Found** via
/// <see cref="SoulPilates.API.Middleware.UnhandledExceptionMiddleware"/>.
///
/// Convention for <see cref="Code"/>: <c>NOT_FOUND.ENTITY_NAME</c> e.g.
/// <c>NOT_FOUND.INVOICE</c>, <c>NOT_FOUND.OWNER</c>.
///
/// **Note**: where the controller currently calls `return NotFound()` directly
/// because it can do the check trivially (e.g. `if (entity is null) return NotFound();`),
/// keep that pattern. This exception type is for the service-layer paths where
/// the "missing" determination is made inside the service.
/// </summary>
public class NotFoundException : Exception
{
    /// <summary>Stable machine-readable error code, e.g. <c>NOT_FOUND.INVOICE</c>.</summary>
    public string Code { get; }

    /// <summary>The ID we looked for (when the caller wants to surface it).</summary>
    public string? EntityId { get; }

    public NotFoundException(string code, string detail, string? entityId = null)
        : base(detail)
    {
        Code = code;
        EntityId = entityId;
    }
}
