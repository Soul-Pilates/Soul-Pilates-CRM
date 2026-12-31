using SoulPilates.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using System;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SoulPilates.Modules.Identity.Presentation;

[ApiController]
[Route("api/customer")]
public class CustomerAuthController : ControllerBase
{
    private readonly ICustomerAuthService _customerAuth;
    // Google OAuth (authorization-code) client — self-gates when unconfigured.
    private readonly IGoogleOAuthService _google;
    private readonly IConfiguration _config;

    public CustomerAuthController(
        ICustomerAuthService customerAuth,
        IGoogleOAuthService google,
        IConfiguration config)
    {
        _customerAuth = customerAuth;
        _google = google;
        _config = config;
    }

    // ── POST /api/customer/register ────────────────────────────────────────────
    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-register")] // P4-S12: 5 req / 60s per IP.
    public async Task<IActionResult> Register([FromBody] CustomerRegisterRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Email) || string.IsNullOrWhiteSpace(req.Password) || string.IsNullOrWhiteSpace(req.FullName))
            return BadRequest(new { message = "Name, email and password are required." });

        if (req.Password.Length < 8)
            return BadRequest(new { message = "Password must be at least 8 characters." });

        try
        {
            var account = await _customerAuth.RegisterAsync(req.FullName, req.Email, req.Password, req.Phone, req.PhoneCountryCode);
            return Ok(new
            {
                message = account.EmailVerified
                    ? "Account created successfully."
                    : "Account created! Please check your email to verify your account.",
                emailVerificationRequired = !account.EmailVerified
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    // ── POST /api/customer/login ───────────────────────────────────────────────
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-login")] // P4-S12: 10 req / 60s per IP.
    public async Task<IActionResult> Login([FromBody] CustomerLoginRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Email) || string.IsNullOrWhiteSpace(req.Password))
            return BadRequest(new { message = "Email and password are required." });

        var result = await _customerAuth.LoginAsync(req.Email, req.Password);
        if (result == null)
            return Unauthorized(new { message = "Invalid email or password, or email not verified." });

        var (token, account) = result.Value;
        return Ok(new
        {
            token,
            fullName = account.FullName,
            email = account.Email,
            clientId = account.ClientId,
            emailVerified = account.EmailVerified
        });
    }

    // ── GET /api/customer/google/enabled ───────────────────────────────────────
    /// <summary>
    /// Self-gate probe. The login/register pages call this and only reveal the
    /// "Continue with Google" button when it returns <c>enabled: true</c>, so the
    /// feature ships dark until real Google credentials are configured.
    /// </summary>
    [HttpGet("google/enabled")]
    [AllowAnonymous]
    public IActionResult GoogleEnabled() => Ok(new { enabled = _google.IsConfigured });

    // ── GET /api/customer/google/start ─────────────────────────────────────────
    /// <summary>
    /// Kicks off the Google authorization-code flow: sets a short-lived HttpOnly
    /// CSRF nonce cookie and 302-redirects the browser to Google's consent
    /// screen. No-ops with 404 when the feature isn't configured.
    /// </summary>
    [HttpGet("google/start")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-login")]
    public IActionResult GoogleStart([FromQuery] string? redirect)
    {
        if (!_google.IsConfigured) return NotFound();

        var redirectUri = _google.ResolveRedirectUri(PublicOrigin());

        var nonce = Guid.NewGuid().ToString("N");
        var safeRedirect = SanitizeRedirect(redirect);
        var state = Base64UrlEncode(JsonSerializer.Serialize(new { n = nonce, r = safeRedirect }));

        Response.Cookies.Append("sp_goauth", nonce, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            MaxAge = TimeSpan.FromMinutes(10),
            Path = "/api/customer/google"
        });

        return Redirect(_google.BuildAuthorizationUrl(state, redirectUri));
    }

    // ── GET /api/customer/google/callback ──────────────────────────────────────
    /// <summary>
    /// Google redirects here with <c>code</c> + <c>state</c>. We validate the
    /// CSRF nonce, exchange the code, sign-in-or-sign-up the customer, then
    /// 302-redirect to the frontend <c>/auth/google</c> landing page carrying the
    /// freshly minted JWT so the browser can store it and land logged in.
    /// </summary>
    [HttpGet("google/callback")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-login")]
    public async Task<IActionResult> GoogleCallback(
        [FromQuery] string? code,
        [FromQuery] string? state,
        [FromQuery] string? error,
        CancellationToken ct)
    {
        if (!_google.IsConfigured) return NotFound();

        var frontend = FrontendBaseUrl();

        if (!string.IsNullOrWhiteSpace(error) || string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state))
            return Redirect($"{frontend}/login?error=google");

        // Decode state → CSRF nonce + post-login redirect target.
        string nonce, redirectTarget;
        try
        {
            var el = JsonDocument.Parse(Encoding.UTF8.GetString(Base64UrlDecode(state))).RootElement;
            nonce = el.TryGetProperty("n", out var n) ? (n.GetString() ?? "") : "";
            redirectTarget = el.TryGetProperty("r", out var r) ? (r.GetString() ?? "") : "";
        }
        catch
        {
            return Redirect($"{frontend}/login?error=google");
        }

        var cookieNonce = Request.Cookies["sp_goauth"];
        Response.Cookies.Delete("sp_goauth", new CookieOptions { Path = "/api/customer/google" });
        if (string.IsNullOrEmpty(cookieNonce) || !string.Equals(cookieNonce, nonce, StringComparison.Ordinal))
            return Redirect($"{frontend}/login?error=google_state");

        var redirectUri = _google.ResolveRedirectUri(PublicOrigin());
        var info = await _google.ExchangeCodeAsync(code, redirectUri, ct);
        if (info == null)
            return Redirect($"{frontend}/login?error=google");

        try
        {
            var (token, account, isNew) = await _customerAuth.SignInWithGoogleAsync(
                info.Sub, info.Email, info.EmailVerified, info.Name);

            var url = $"{frontend}/auth/google" +
                $"?token={Uri.EscapeDataString(token)}" +
                $"&name={Uri.EscapeDataString(account.FullName ?? string.Empty)}" +
                $"&email={Uri.EscapeDataString(account.Email ?? string.Empty)}" +
                $"&clientId={Uri.EscapeDataString(account.ClientId ?? string.Empty)}" +
                $"&isNew={(isNew ? "1" : "0")}";
            if (!string.IsNullOrEmpty(redirectTarget))
                url += $"&redirect={Uri.EscapeDataString(redirectTarget)}";

            return Redirect(url);
        }
        catch
        {
            return Redirect($"{frontend}/login?error=google");
        }
    }

    // ── Google flow helpers ─────────────────────────────────────────────────────

    /// <summary>Public HTTPS origin of the current request (honours the proxy's forwarded proto).</summary>
    private string PublicOrigin() => $"{Request.Scheme}://{Request.Host}";

    /// <summary>
    /// Where to send the browser after the callback — the customer frontend.
    /// Uses <c>PublicSite:BaseUrl</c> (the app's PUBLIC_APP_URL), falling back to
    /// the request origin (frontend + API share the domain).
    /// </summary>
    private string FrontendBaseUrl()
    {
        var configured = _config["PublicSite:BaseUrl"];
        return string.IsNullOrWhiteSpace(configured) ? PublicOrigin() : configured.TrimEnd('/');
    }

    /// <summary>Open-redirect guard: only allow same-site relative paths.</summary>
    private static string SanitizeRedirect(string? redirect)
    {
        if (string.IsNullOrWhiteSpace(redirect)) return "";
        if (!redirect.StartsWith("/") || redirect.StartsWith("//")) return "";
        return redirect;
    }

    private static string Base64UrlEncode(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static byte[] Base64UrlDecode(string input)
    {
        var s = input.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
        }
        return Convert.FromBase64String(s);
    }

    // ── GET /api/customer/verify-email?token= ─────────────────────────────────
    [HttpGet("verify-email")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-login")] // P4-S12: shares the auth-login 10/60s bucket.
    public async Task<IActionResult> VerifyEmail([FromQuery] string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return BadRequest(new { message = "Token is required." });

        var success = await _customerAuth.VerifyEmailAsync(token);
        if (!success)
            return BadRequest(new { message = "Invalid or expired verification token." });

        return Ok(new { message = "Email verified successfully! You can now log in." });
    }

    // ── GET /api/customer/me ───────────────────────────────────────────────────
    [HttpGet("me")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> Me()
    {
        var accountId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (accountId == null) return Unauthorized();

        var account = await _customerAuth.GetAccountByIdAsync(accountId);
        if (account == null) return NotFound();

        return Ok(new
        {
            account.Id,
            account.FullName,
            account.Email,
            account.PhoneNumber,
            account.CountryOfOrigin,
            account.ClientId,
            account.EmailVerified,
            account.OnboardingCompleted,
            account.DateOfBirth,
            account.MedicalHistory,
            account.ReferralSource,
            account.CreatedAt
        });
    }

    // ── PUT /api/customer/profile ──────────────────────────────────────────────
    [HttpPut("profile")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> UpdateProfile([FromBody] CustomerProfileRequest req)
    {
        var accountId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (accountId == null) return Unauthorized();

        var success = await _customerAuth.UpdateProfileAsync(accountId, req.FullName, req.Phone, req.Country);
        if (!success) return NotFound();
        return Ok(new { message = "Profile updated." });
    }

    // ── POST /api/customer/onboarding ────────────────────────────────────
    [HttpPost("onboarding")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> CompleteOnboarding([FromBody] OnboardingRequest req)
    {
        var accountId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (accountId == null) return Unauthorized();

        await _customerAuth.CompleteOnboardingAsync(accountId, req.DateOfBirth, req.MedicalHistory, req.ReferralSource);
        return Ok(new { message = "Onboarding complete." });
    }

    // ── POST /api/customer/forgot-password ─────────────────────────────────────
    /// <summary>
    /// Anti-enumeration password-reset request endpoint. Always returns 200
    /// with a generic message regardless of whether the email belongs to a
    /// registered account. Rate-limited under the existing auth-register
    /// bucket (5 req / 60s / IP) to mute scripted enumeration attempts even
    /// though the response itself doesn't leak.
    /// </summary>
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-register")]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Email))
            return BadRequest(new { message = "Email is required." });

        await _customerAuth.RequestPasswordResetAsync(req.Email);

        // Generic response shape — DO NOT leak whether the email exists.
        // The service is also anti-enumeration internally; this is defence
        // in depth so a future refactor can't accidentally drop the guard.
        return Ok(new
        {
            message = "If an account exists for that email, a reset link is on its way. Please check your inbox."
        });
    }

    // ── POST /api/customer/reset-password ──────────────────────────────────────
    /// <summary>
    /// Consume a password-reset token from the user's email and rotate the
    /// password. Same rate-limit bucket as forgot-password — these flows
    /// share a single brute-force surface.
    /// </summary>
    [HttpPost("reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-register")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Token))
            return BadRequest(new { message = "Reset token is required." });
        if (string.IsNullOrWhiteSpace(req.NewPassword))
            return BadRequest(new { message = "New password is required." });
        if (req.NewPassword.Length < 8)
            return BadRequest(new { message = "Password must be at least 8 characters." });

        var ok = await _customerAuth.ResetPasswordAsync(req.Token, req.NewPassword);
        if (!ok)
        {
            return BadRequest(new
            {
                message = "This reset link is invalid or has expired. Please request a new one."
            });
        }

        return Ok(new { message = "Your password has been reset. You can now log in with your new password." });
    }
}
