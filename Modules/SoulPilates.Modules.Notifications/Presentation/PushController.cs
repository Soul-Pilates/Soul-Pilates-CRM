using Microsoft.Extensions.Logging;
using SoulPilates.Modules.Notifications.Contracts;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SoulPilates.Modules.Notifications.Presentation;

/// <summary>
/// PWA push subscription management. The frontend's <c>push-client.js</c>
/// talks to these endpoints to wire <c>navigator.serviceWorker</c>'s
/// PushManager to our backend.
/// </summary>
[ApiController]
[Route("api/push")]
[Authorize]
public class PushController : ControllerBase
{
    private readonly IPushService _push;
    private readonly INotificationUsers _users;
    private readonly ILogger<PushController> _logger;

    public PushController(IPushService push, INotificationUsers users, ILogger<PushController> logger)
    {
        _push = push;
        _users = users;
        _logger = logger;
    }

    /// <summary>
    /// Public VAPID identity. The browser's <c>pushManager.subscribe()</c>
    /// needs this to sign its registration with the upstream push service.
    /// Anonymous so the page can fetch it before the user is logged in
    /// (though today we only call it from authenticated settings).
    /// </summary>
    [HttpGet("vapid-public-key")]
    [AllowAnonymous]
    public IActionResult GetVapidPublicKey()
    {
        var key = _push.GetVapidPublicKey();
        return Ok(new { publicKey = key });
    }

    /// <summary>Register / refresh this browser's subscription.</summary>
    [HttpPost("subscribe")]
    public async Task<IActionResult> Subscribe([FromBody] SubscribePushRequest request)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();
        var userAgent = Request.Headers.UserAgent.ToString();
        var sub = await _push.SubscribeAsync(userId, request, string.IsNullOrWhiteSpace(userAgent) ? null : userAgent);
        return Ok(new { id = sub.Id });
    }

    /// <summary>Drop a subscription (called by "remove device" in settings).</summary>
    [HttpDelete("subscribe")]
    public async Task<IActionResult> Unsubscribe([FromBody] UnsubscribeRequest request)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();
        if (string.IsNullOrWhiteSpace(request.Endpoint))
            return BadRequest(new { message = "Endpoint is required." });
        await _push.UnsubscribeAsync(userId, request.Endpoint);
        return NoContent();
    }

    /// <summary>List my registered devices for the settings UI.</summary>
    [HttpGet("devices")]
    public async Task<IActionResult> ListDevices()
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();
        var devices = await _push.ListMyDevicesAsync(userId);
        return Ok(devices.Select(d => new
        {
            id = d.Id,
            endpoint = d.Endpoint,
            userAgent = d.UserAgent,
            lastDeliveredAt = d.LastDeliveredAt,
            createdAt = d.CreatedAt,
        }));
    }

    /// <summary>
    /// Send a test ping to all of my own devices. Useful for verifying the
    /// permission grant + subscription round-trip without waiting for a real
    /// trigger to fire.
    /// </summary>
    [HttpPost("test")]
    public async Task<IActionResult> SendTest()
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();
        var actorName = User.FindFirst(ClaimTypes.Name)?.Value ?? "there";
        var count = await _push.EnqueueAsync(userId, new PushPayload
        {
            Title = "🌙 Test notification",
            Body = $"Hi {actorName} — if you see this, push is working!",
            Icon = "/icons/icon-192.png",
            Badge = "/icons/icon-192.png",
            Url = "/admin/settings",
            Tag = "test-ping",
        });
        return Ok(new { devicesQueued = count });
    }

    // ── Per-user preferences ──────────────────────────────────────────
    // Drives the Notifications tab inside the user's profile modal. Each
    // user owns exactly one preferences sub-document; the publisher reads
    // it on every PublishAsync. Saved as an embedded doc on User to
    // avoid a second round-trip per notification.

    /// <summary>
    /// Fetch the caller's preferences. Synthesises defaults
    /// (<c>Enabled = true</c>, no overrides) when the sub-doc is missing
    /// so the UI can always render a coherent state.
    /// </summary>
    [HttpGet("preferences")]
    public async Task<IActionResult> GetPreferences()
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        var user = await _users.GetAsync(userId);
        if (user is null) return NotFound();

        var prefs = user.NotificationPreferences ?? new NotificationPreferences();
        return Ok(new
        {
            enabled = prefs.Enabled,
            emailFallbackEnabled = prefs.EmailFallbackEnabled,
            categoryOverrides = prefs.CategoryOverrides,
        });
    }

    /// <summary>Replace the caller's preferences in one shot.</summary>
    [HttpPut("preferences")]
    public async Task<IActionResult> UpdatePreferences([FromBody] UpdatePreferencesRequest body)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        var prefs = new NotificationPreferences
        {
            Enabled = body.Enabled,
            EmailFallbackEnabled = body.EmailFallbackEnabled,
            CategoryOverrides = body.CategoryOverrides ?? new Dictionary<string, bool>(),
        };

        if (!await _users.SaveAsync(userId, prefs)) return NotFound();
        return NoContent();
    }

    // ── Helpers ────────────────────────────────────────────────────────

    private string? CurrentUserId()
    {
        // The JWT issued by AuthService puts the user id in NameIdentifier.
        // Matches the pattern InstructorController / MeController already use.
        var sub = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                  ?? User.FindFirst("sub")?.Value;
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }
}
