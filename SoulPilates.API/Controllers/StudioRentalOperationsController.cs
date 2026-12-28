using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using System.Linq;

namespace SoulPilates.API.Controllers;

[ApiController]
[Route("api/studio-rentals")]
[Authorize(Roles = "Admin,Receptionist,HeadInstructor,Manager,Owner,SuperAdmin")]
public sealed class StudioRentalOperationsController(
    ISchedulingService scheduling) : ControllerBase
{
    [HttpGet("blueprints")]
    public async Task<IActionResult> GetBlueprints()
    {
        var items = await scheduling.GetAllBlueprintsAsync();
        return Ok(items.Where(b => b.IsFreelance));
    }

    [HttpPost("classes")]
    public async Task<IActionResult> CreateClass([FromBody] CalendarSession session)
    {
        try
        {
            var created = await scheduling.CreateFreelanceSessionAsync(session);
            return Ok(created);
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("classes/{id}/finalize")]
    public async Task<IActionResult> FinalizeClass(string id, [FromBody] FinalizeStudioRentalClassRequest request)
    {
        try
        {
            var result = await scheduling.CompleteFreelanceSessionAsync(id, request.Headcount);
            if (result == null)
                return NotFound(new { message = "Freelance session not found or not a freelance session." });
            return Ok(result);
        }
        catch (SoulPilates.Core.Exceptions.BusinessRuleException ex)
        {
            return BadRequest(new { message = ex.Message, code = ex.Code });
        }
    }
}

public sealed class FinalizeStudioRentalClassRequest
{
    public int Headcount { get; set; }
}
