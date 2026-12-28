namespace SoulPilates.Modules.Scheduling.Contracts;

/// <summary>
/// Thrown when a request is structurally well-formed but a domain business rule
/// refuses to honour it (e.g. "package would go to negative balance",
/// "cannot delete the only owner with 100% equity", "month is locked").
///
/// **Maps to HTTP 409 Conflict** via
/// <see cref="SoulPilates.API.Middleware.UnhandledExceptionMiddleware"/> — the
/// request is valid, the server understood it, but state-of-the-world says no.
///
/// **Distinct from <see cref="ValidationException"/>**, which is "your input
/// is malformed", and from <see cref="System.InvalidOperationException"/>, which
/// indicates a programming error / unexpected state.
///
/// Use the <see cref="Code"/> property to give the frontend a stable
/// machine-readable identifier even if we later i18n the <see cref="Detail"/>
/// message. Convention: <c>BUSINESS.SCREAMING_SNAKE_SLUG</c> e.g.
/// <c>BUSINESS.PACKAGE_NEGATIVE_BALANCE</c>.
/// </summary>
public class BusinessRuleException : Exception
{
    /// <summary>Stable machine-readable error code, e.g. <c>BUSINESS.MONTH_LOCKED</c>.</summary>
    public string Code { get; }

    /// <summary>Optional structured context (e.g. <c>{ "month": 5, "year": 2026 }</c>).</summary>
    public IReadOnlyDictionary<string, object?>? Extensions { get; }

    public BusinessRuleException(string code, string detail, IReadOnlyDictionary<string, object?>? extensions = null)
        : base(detail)
    {
        Code = code;
        Extensions = extensions;
    }

    public BusinessRuleException(string code, string detail, Exception inner)
        : base(detail, inner)
    {
        Code = code;
        Extensions = null;
    }
}
