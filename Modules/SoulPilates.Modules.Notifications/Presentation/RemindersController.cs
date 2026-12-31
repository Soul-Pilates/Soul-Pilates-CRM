using SoulPilates.Modules.Notifications.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SoulPilates.Modules.Notifications.Presentation;

/// <summary>
/// P3-S08 — admin manual-fire endpoint for the reminder background
/// job. The hourly <see cref="SoulPilates.Modules.Notifications.Application.BookingReminderBackgroundService"/>
/// is the production driver; this controller exists so an owner can
/// validate the workflow end-to-end (smoke test after deploy) or
/// re-trigger the job during incident response without restarting
/// the API.
/// </summary>
[ApiController]
[Authorize(Roles = "Admin,Owner")]
[Route("api/admin/reminders")]
public class RemindersController : ControllerBase
{
    private readonly IReminderService _reminderService;

    public RemindersController(IReminderService reminderService)
    {
        _reminderService = reminderService;
    }

    /// <summary>
    /// Run the reminder dispatcher once against the current clock and
    /// return the count of emails sent. Idempotent against re-runs
    /// within the same window because <c>Attendance.RemindersSent</c>
    /// holds per-window tags.
    /// </summary>
    [HttpPost("run")]
    public async Task<IActionResult> RunNow(CancellationToken cancellationToken)
    {
        var nowUtc = DateTime.UtcNow;
        var sent = await _reminderService.SendDueRemindersAsync(nowUtc, cancellationToken);
        return Ok(new { sent, at = nowUtc });
    }
}
