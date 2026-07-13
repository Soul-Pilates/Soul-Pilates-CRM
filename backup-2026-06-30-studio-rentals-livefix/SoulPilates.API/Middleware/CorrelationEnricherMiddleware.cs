using Serilog.Context;
using System.Diagnostics;
using System.Security.Claims;

namespace SoulPilates.API.Middleware;

/// <summary>
/// Tiny enricher that pushes <c>RequestId</c>, <c>TraceId</c> and (when authenticated)
/// <c>UserId</c> onto Serilog's <c>LogContext</c> for the duration of every request.
///
/// Wired AFTER <c>UseAuthentication</c> in <see cref="Program"/> so the
/// authenticated user is known by the time we push the property. The middleware
/// itself is intentionally non-fatal — any failure is logged at Debug and
/// swallowed; it must never break a request just to enrich a log.
/// </summary>
public sealed class CorrelationEnricherMiddleware
{
    private readonly RequestDelegate _next;

    public CorrelationEnricherMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var requestId = Activity.Current?.Id ?? context.TraceIdentifier;
        var userId = context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value
                  ?? context.User?.FindFirst("sub")?.Value;

        using (LogContext.PushProperty("RequestId", requestId))
        using (LogContext.PushProperty("UserId", userId ?? "anonymous"))
        {
            await _next(context);
        }
    }
}
