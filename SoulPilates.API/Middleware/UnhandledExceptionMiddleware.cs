using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Serilog.Context;
using SoulPilates.SharedKernel.Exceptions;

namespace SoulPilates.API.Middleware;

/// <summary>
/// Global exception handler.
///
/// <para>
/// <b>P4-S10b update:</b> Recognises the typed exception family from
/// <c>SoulPilates.SharedKernel.Exceptions</c> and maps each to its canonical HTTP
/// status code, with the body rendered as RFC-7807 ProblemDetails. Anything
/// it doesn't recognise still becomes a 500 — the original P4-S10 contract.
/// </para>
///
/// **Exception → status mapping:**
/// <list type="table">
///   <listheader><term>Exception</term><description>Status · Type</description></listheader>
///   <item><term><see cref="ValidationException"/></term><description>400 · <c>validation</c></description></item>
///   <item><term><see cref="ForbiddenException"/>, <see cref="UnauthorizedAccessException"/></term><description>403 · <c>forbidden</c></description></item>
///   <item><term><see cref="NotFoundException"/></term><description>404 · <c>not-found</c></description></item>
///   <item><term><see cref="InsufficientStockException"/></term><description>409 · <c>insufficient-stock</c></description></item>
///   <item><term><see cref="BusinessRuleException"/></term><description>409 · <c>business-rule</c></description></item>
///   <item><term>Anything else</term><description>500 · <c>internal</c></description></item>
/// </list>
///
/// **Log levels:**
/// <list type="bullet">
///   <item>500 → <c>Error</c> (becomes a GlitchTip Issue — operator should investigate).</item>
///   <item>4xx → <c>Warning</c> (visible in logs + breadcrumbs, but not paged — these are expected outcomes).</item>
/// </list>
///
/// **Response shape** for ALL paths (including 500) is RFC-7807 ProblemDetails.
/// The 500 response in Production never leaks <c>ex.Message</c>; 4xx responses
/// always do (they're the caller's actionable error message).
/// </summary>
public sealed class UnhandledExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<UnhandledExceptionMiddleware> _logger;
    private readonly IHostEnvironment _env;

    public UnhandledExceptionMiddleware(
        RequestDelegate next,
        ILogger<UnhandledExceptionMiddleware> logger,
        IHostEnvironment env)
    {
        _next = next;
        _logger = logger;
        _env = env;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            // Resolve the canonical HTTP status + type slug from the exception
            // identity. The order matters because some exceptions inherit from
            // others (InsufficientStockException : InvalidOperationException) —
            // the specific case must come first.
            var (status, typeSlug, isBusinessOutcome) = ResolveStatus(ex);

            using (LogContext.PushProperty("Path", context.Request.Path.Value))
            using (LogContext.PushProperty("Method", context.Request.Method))
            using (LogContext.PushProperty("TraceId", Activity.Current?.Id ?? context.TraceIdentifier))
            using (LogContext.PushProperty("ExceptionType", ex.GetType().FullName))
            using (LogContext.PushProperty("ExceptionCode", ExtractCode(ex)))
            using (LogContext.PushProperty("HttpStatus", status))
            {
                if (isBusinessOutcome)
                {
                    // 4xx-mapped exceptions are expected outcomes. Log at Warning
                    // so they're visible in the breadcrumb trail but don't page
                    // the operator via GlitchTip Issue creation.
                    _logger.LogWarning(
                        "Request {Method} {Path} rejected: {ExceptionType} → {HttpStatus}",
                        context.Request.Method,
                        context.Request.Path,
                        ex.GetType().Name,
                        status);
                }
                else
                {
                    // Genuinely unexpected — paged via GlitchTip.
                    _logger.LogError(
                        ex,
                        "Unhandled exception escaped the controller stack for {Method} {Path}",
                        context.Request.Method,
                        context.Request.Path);
                }
            }

            if (context.Response.HasStarted)
            {
                // Too late to send a clean response — the log + GlitchTip Issue
                // are the only forensic record we'll have.
                return;
            }

            var requestId = Activity.Current?.Id ?? context.TraceIdentifier;
            var problem = new ProblemDetails
            {
                Type = $"https://soulpilates.com.vn/errors/{typeSlug}",
                Title = TitleFor(status),
                Status = status,
                Detail = isBusinessOutcome ? ex.Message : $"Reference: {requestId}",
                Instance = context.Request.Path,
            };
            problem.Extensions["traceId"] = requestId;

            // Surface the machine-readable code (e.g. VALIDATION.EMAIL_REQUIRED)
            // when the exception carries one. Frontend can branch on this for
            // i18n + targeted UX without parsing the human-readable detail.
            var code = ExtractCode(ex);
            if (code is not null) problem.Extensions["code"] = code;

            // Lift any structured extensions from the typed exception (e.g.
            // BusinessRuleException carries { month, year } for a locked-month
            // refusal).
            var extras = ExtractExtensions(ex);
            if (extras is not null)
            {
                foreach (var kvp in extras)
                {
                    problem.Extensions[kvp.Key] = kvp.Value;
                }
            }

            if (_env.IsDevelopment() && !isBusinessOutcome)
            {
                // Dev convenience for the 500-path only — leak the stack to
                // make local triage tractable. 4xx paths don't need this; their
                // Detail is already the human-readable message.
                problem.Extensions["exceptionType"] = ex.GetType().FullName;
                problem.Extensions["exceptionMessage"] = ex.Message;
                problem.Extensions["stackTrace"] = ex.StackTrace;
            }

            context.Response.Clear();
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/problem+json";
            await context.Response.WriteAsync(
                JsonSerializer.Serialize(problem),
                context.RequestAborted);
        }
    }

    /// <summary>
    /// Resolve the canonical HTTP status + type-slug from the exception identity.
    /// </summary>
    /// <remarks>
    /// **Ordering matters.** <see cref="InsufficientStockException"/> derives
    /// from <see cref="InvalidOperationException"/> — but we want the
    /// specific 409 mapping, not the generic 500. So the typed cases come
    /// first, and the fallback is at the bottom.
    ///
    /// <para>
    /// <b>P4-S10b design decision:</b> we deliberately do NOT map BCL
    /// <see cref="ArgumentException"/> or <see cref="InvalidOperationException"/>
    /// here. The existing per-controller try/catch blocks (24 controllers,
    /// ~30 catches) translate them to controller-specific status codes
    /// (400 / 404 / 409 depending on context) which are correct for their
    /// cases. Forcibly removing those catches would create a one-size-fits-all
    /// mapping that loses the controller-local intent.
    /// </para>
    /// <para>
    /// **Net effect**: new code should throw the typed family
    /// (<see cref="ValidationException"/>, <see cref="BusinessRuleException"/>,
    /// <see cref="NotFoundException"/>, <see cref="ForbiddenException"/>) so it
    /// flows uniformly through this middleware. Existing code keeps its
    /// per-controller catches as a working safety net. The 24-controller
    /// catch-normalisation sweep is filed as <c>P4-S10c</c> for a future slice.
    /// </para>
    /// </remarks>
    private static (int Status, string TypeSlug, bool IsBusinessOutcome) ResolveStatus(Exception ex) => ex switch
    {
        ValidationException             => (StatusCodes.Status400BadRequest,   "validation",          true),
        ForbiddenException              => (StatusCodes.Status403Forbidden,    "forbidden",           true),
        UnauthorizedAccessException     => (StatusCodes.Status403Forbidden,    "forbidden",           true),
        NotFoundException               => (StatusCodes.Status404NotFound,     "not-found",           true),
        InsufficientStockException      => (StatusCodes.Status409Conflict,     "insufficient-stock",  true),
        BusinessRuleException           => (StatusCodes.Status409Conflict,     "business-rule",       true),
        _                               => (StatusCodes.Status500InternalServerError, "internal",     false),
    };

    private static string TitleFor(int status) => status switch
    {
        400 => "Validation failed.",
        403 => "Forbidden.",
        404 => "Not found.",
        409 => "Conflict.",
        _   => "An internal error occurred.",
    };

    private static string? ExtractCode(Exception ex) => ex switch
    {
        ValidationException v       => v.Code,
        ForbiddenException f        => f.Code,
        NotFoundException n         => n.Code,
        BusinessRuleException b     => b.Code,
        InsufficientStockException  => "BUSINESS.INSUFFICIENT_STOCK",
        _                           => null,
    };

    private static IReadOnlyDictionary<string, object?>? ExtractExtensions(Exception ex) => ex switch
    {
        ValidationException v       => v.Extensions,
        BusinessRuleException b     => b.Extensions,
        InsufficientStockException s => new Dictionary<string, object?>
        {
            ["skuId"]     = s.SkuId,
            ["requested"] = s.Requested,
            ["available"] = s.Available,
        },
        NotFoundException n when n.EntityId is not null => new Dictionary<string, object?>
        {
            ["entityId"] = n.EntityId,
        },
        _ => null,
    };
}
