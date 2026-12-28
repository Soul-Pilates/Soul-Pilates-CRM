namespace SoulPilates.SharedKernel.Exceptions;

/// <summary>
/// Thrown when a request's input fails domain-level validation — e.g.
/// "Email is required", "Password must be ≥ 8 chars", "Amount must be positive".
///
/// **Maps to HTTP 400 Bad Request** via
/// <see cref="SoulPilates.API.Middleware.UnhandledExceptionMiddleware"/>.
///
/// **Distinct from <see cref="BusinessRuleException"/>**: validation is "I can
/// tell from the input alone that this won't work"; business-rule is "given
/// the current state of the world, this won't work".
///
/// Convention for <see cref="Code"/>: <c>VALIDATION.SCREAMING_SNAKE_SLUG</c>
/// e.g. <c>VALIDATION.EMAIL_REQUIRED</c>, <c>VALIDATION.PASSWORD_TOO_SHORT</c>.
/// </summary>
public class ValidationException : Exception
{
    /// <summary>Stable machine-readable error code, e.g. <c>VALIDATION.EMAIL_REQUIRED</c>.</summary>
    public string Code { get; }

    /// <summary>Optional structured context (e.g. field name, expected range).</summary>
    public IReadOnlyDictionary<string, object?>? Extensions { get; }

    public ValidationException(string code, string detail, IReadOnlyDictionary<string, object?>? extensions = null)
        : base(detail)
    {
        Code = code;
        Extensions = extensions;
    }
}
