using System.Threading;
using System.Threading.Tasks;

namespace SoulPilates.Modules.Identity.Contracts;

/// <summary>
/// Minimal Google OAuth 2.0 authorization-code client. Builds the consent-screen
/// URL and exchanges the returned <c>code</c> for a verified user identity.
/// Deliberately dependency-free (no Google.Apis.Auth NuGet) — the id_token is
/// received directly from Google's token endpoint over a server-to-server TLS
/// call authenticated with our client secret, so we validate its
/// <c>aud</c>/<c>iss</c>/<c>exp</c> claims and trust it without re-fetching JWKS.
/// </summary>
public interface IGoogleOAuthService
{
    /// <summary>Whether a client id + secret are configured (feature self-gate).</summary>
    bool IsConfigured { get; }

    /// <summary>
    /// Resolve the exact redirect URI Google will call back. Prefers the
    /// configured <c>GoogleAuth:RedirectUri</c>; otherwise derives it from the
    /// public origin as <c>{origin}/api/customer/google/callback</c>.
    /// </summary>
    string ResolveRedirectUri(string publicOrigin);

    /// <summary>Build the Google consent-screen URL to redirect the browser to.</summary>
    string BuildAuthorizationUrl(string state, string redirectUri);

    /// <summary>
    /// Exchange an authorization <c>code</c> for the caller's verified identity.
    /// Returns null if the exchange fails or the id_token doesn't validate.
    /// </summary>
    Task<GoogleUserInfo?> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct = default);
}

/// <summary>Verified identity claims extracted from a Google id_token.</summary>
public class GoogleUserInfo
{
    /// <summary>Stable Google subject id (the <c>sub</c> claim).</summary>
    public string Sub { get; set; } = null!;
    public string Email { get; set; } = null!;
    public bool EmailVerified { get; set; }
    public string? Name { get; set; }
}
