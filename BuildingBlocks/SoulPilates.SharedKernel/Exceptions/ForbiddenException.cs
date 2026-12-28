namespace SoulPilates.SharedKernel.Exceptions;

/// <summary>
/// Thrown when an authenticated caller is operating on a resource they don't
/// own. Distinct from a missing-JWT 401: the JWT is valid, the caller is just
/// not authorised for this specific resource.
///
/// **Maps to HTTP 403 Forbidden** via
/// <see cref="SoulPilates.API.Middleware.UnhandledExceptionMiddleware"/>.
///
/// Convention for <see cref="Code"/>: <c>FORBIDDEN.SCREAMING_SNAKE_SLUG</c>
/// e.g. <c>FORBIDDEN.BOOKING_NOT_YOURS</c>.
///
/// **Note**: <see cref="UnauthorizedAccessException"/> (BCL) is also mapped to
/// 403 by the middleware, so existing services that throw the BCL type continue
/// to work. New code should prefer this typed exception for the explicit
/// machine-readable <see cref="Code"/>.
/// </summary>
public class ForbiddenException : Exception
{
    /// <summary>Stable machine-readable error code, e.g. <c>FORBIDDEN.BOOKING_NOT_YOURS</c>.</summary>
    public string Code { get; }

    public ForbiddenException(string code, string detail)
        : base(detail)
    {
        Code = code;
    }
}
