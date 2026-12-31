using SoulPilates.Modules.Notifications.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SoulPilates.Modules.Notifications.Presentation;

/// <summary>
/// Admin-only CRUD for the notification matrix. Backs the
/// <c>Notification Matrix</c> card in <c>Global Settings</c>.
/// </summary>
[ApiController]
[Route("api/notification-rules")]
[Authorize(Roles = "Admin")]
public class NotificationRuleController : ControllerBase
{
    private readonly INotificationRuleService _rules;

    public NotificationRuleController(INotificationRuleService rules)
    {
        _rules = rules;
    }

    /// <summary>Return the full matrix. Client groups by category.</summary>
    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var rules = await _rules.GetAllAsync();
        return Ok(rules);
    }

    /// <summary>
    /// Upsert a single matrix cell. Category is the enum name (e.g.
    /// <c>"NewBooking"</c>); role is one of <c>"Admin" | "Manager" |
    /// "Instructor"</c>.
    /// </summary>
    [HttpPut("{category}/{role}")]
    public async Task<IActionResult> Upsert(string category, string role, [FromBody] UpsertRequest body)
    {
        if (!Enum.TryParse<NotificationCategory>(category, ignoreCase: true, out var cat))
            return BadRequest(new { message = $"Unknown category '{category}'." });

        var saved = await _rules.UpsertAsync(cat, role, body.IsEnabled, body.IsLocked, body.EmailFallbackEnabled);
        return Ok(saved);
    }
}
