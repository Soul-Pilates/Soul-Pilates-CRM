using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Interfaces;

namespace SoulPilates.API.Controllers;

[ApiController]
[Route("api/staff-kpi")]
[Authorize(Roles = "Admin,Receptionist,HeadInstructor")]
public class StaffKpiController : ControllerBase
{
    private readonly IStaffKpiService _kpi;

    public StaffKpiController(IStaffKpiService kpi) => _kpi = kpi;

    [HttpGet("eligible-staff")]
    public async Task<IActionResult> ListEligibleStaff([FromQuery] string staffType, [FromQuery] int year, [FromQuery] int month, CancellationToken ct)
        => Ok(await _kpi.ListEligibleStaffAsync(staffType, year, month, ct));

    [HttpGet("config")]
    public async Task<IActionResult> GetConfig([FromQuery] string staffId, [FromQuery] string staffType, [FromQuery] int year, [FromQuery] int month, CancellationToken ct)
    {
        try
        {
            return Ok(await _kpi.GetOrCreateConfigAsync(staffId, staffType, year, month, ct));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPut("config")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> UpdateConfig([FromBody] UpdateStaffKpiConfigRequest request, CancellationToken ct)
    {
        try
        {
            return Ok(await _kpi.UpdateConfigAsync(request, ct));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPut("eligibility")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> UpdateEligibility([FromBody] UpdateStaffKpiEligibilityRequest request, CancellationToken ct)
    {
        await _kpi.UpdateEligibilityAsync(request, ct);
        return Ok();
    }
}
