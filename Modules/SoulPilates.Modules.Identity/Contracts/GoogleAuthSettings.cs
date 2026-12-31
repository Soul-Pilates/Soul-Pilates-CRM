namespace SoulPilates.Modules.Identity.Contracts;

/// <summary>
/// Google OAuth 2.0 (authorization-code flow) configuration. Bound from the
/// <c>GoogleAuth</c> config section, which the container populates from the
/// <c>GOOGLE_CLIENT_ID</c> / <c>GOOGLE_CLIENT_SECRET</c> / <c>GOOGLE_REDIRECT_URI</c>
/// environment variables (see docker-compose <c>GoogleAuth__*</c> mappings).
///
/// SELF-GATING: when <see cref="ClientId"/> or <see cref="ClientSecret"/> is
/// blank the feature is considered disabled — the API routes no-op (404) and
/// the frontend hides the "Continue with Google" button. This lets the code
/// ship dark and light up the moment real credentials are added, with no
/// redeploy of logic.
/// </summary>
public class GoogleAuthSettings
{
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }

    /// <summary>
    /// The OAuth redirect/callback URI registered in Google Cloud Console. Must
    /// exactly match, e.g. <c>https://soulpilates.com.vn/api/customer/google/callback</c>
    /// (prod) or <c>https://staging.soulpilates.com.vn/api/customer/google/callback</c>
    /// (staging). If left blank the service derives it from the incoming request
    /// origin + <c>/api/customer/google/callback</c>.
    /// </summary>
    public string? RedirectUri { get; set; }

    /// <summary>True only when both client id and secret are present.</summary>
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}
