using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Interfaces;

namespace SoulPilates.API.Controllers;

[ApiController]
[Route("api/receptionist-kpi")]
[Authorize(Roles = "Admin,Receptionist,HeadInstructor")]
public class ReceptionistKpiController : ControllerBase
{
    private readonly IReceptionistKpiService _kpi;

    public ReceptionistKpiController(IReceptionistKpiService kpi) => _kpi = kpi;

    [HttpGet("dashboard")]
    public async Task<IActionResult> GetDashboard(
        [FromQuery] int? year,
        [FromQuery] int? month,
        [FromQuery] string? staffId,
        [FromQuery] string? date,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var isAdmin = User.IsInRole("Admin");
        var effectiveStaffId = isAdmin ? staffId : ResolveOwnStaffId();
        if (!isAdmin && string.IsNullOrWhiteSpace(effectiveStaffId))
            return BadRequest(new { message = "This receptionist login is not linked to a staff profile yet." });

        try
        {
            var dto = await _kpi.GetDashboardAsync(
                year ?? now.Year,
                month ?? now.Month,
                effectiveStaffId,
                date,
                isAdmin,
                ct);
            return Ok(dto);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPut("month-config")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> UpdateMonthConfig(
        [FromBody] UpdateReceptionistMonthConfigRequest request,
        CancellationToken ct)
    {
        try
        {
            return Ok(await _kpi.UpsertMonthConfigAsync(request, ct));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    // ── Full per-month settings (KPI settings page, admin only) ──

    [HttpGet("month-settings")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> GetMonthSettings([FromQuery] int? year, [FromQuery] int? month, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        try { return Ok(await _kpi.GetMonthSettingsAsync(year ?? now.Year, month ?? now.Month, ct)); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPut("month-settings")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> UpdateMonthSettings([FromBody] UpdateReceptionistMonthSettingsRequest request, CancellationToken ct)
    {
        try { return Ok(await _kpi.UpsertMonthSettingsAsync(request, ct)); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    // ── Custom (one-off) daily tasks ─────────────────────────────

    [HttpGet("custom-tasks")]
    public async Task<IActionResult> GetCustomTasks([FromQuery] string date, CancellationToken ct)
    {
        try { return Ok(await _kpi.GetCustomTasksAsync(date, ct)); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("custom-tasks")]
    public async Task<IActionResult> AddCustomTask([FromBody] AddReceptionistCustomTaskRequest request, CancellationToken ct)
    {
        try { return Ok(await _kpi.AddCustomTaskAsync(request, ct)); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpDelete("custom-tasks/{id}")]
    public async Task<IActionResult> DeleteCustomTask(string id, CancellationToken ct)
        => (await _kpi.DeleteCustomTaskAsync(id, ct)) ? Ok(new { success = true }) : NotFound();

    [HttpPut("daily-tasks")]
    public async Task<IActionResult> UpdateDailyTasks(
        [FromBody] UpdateReceptionistTaskLogRequest request,
        CancellationToken ct)
    {
        var isAdmin = User.IsInRole("Admin");
        var effectiveStaffId = isAdmin ? request.StaffId : ResolveOwnStaffId();
        if (string.IsNullOrWhiteSpace(effectiveStaffId))
            return BadRequest(new { message = "Receptionist staff id is required." });

        try
        {
            var completed = await _kpi.UpdateDailyTaskLogAsync(
                effectiveStaffId,
                request.DateKey,
                request.CompletedTaskIds,
                ct);
            return Ok(new { completedTaskIds = completed });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    private string? ResolveOwnStaffId()
        => User.FindFirst("staff_id")?.Value;
}
