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
    ISchedulingService scheduling, IStaffService staffService) : ControllerBase
{
    [HttpGet("blueprints")]
    public async Task<IActionResult> GetBlueprints()
    {
        var items = await scheduling.GetAllBlueprintsAsync();
        return Ok(items.Where(b => b.IsFreelance));
    }

    [HttpPost("instructors")]
    public async Task<IActionResult> CreateInstructor([FromBody] CreateStudioRentalInstructorRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return BadRequest(new { message = "Name is required." });

        var staff = await staffService.CreateStaffAsync(new Staff
        {
            Name = request.Name.Trim(),
            Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim(),
            Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim(),
            Role = "FREELANCE",
            CommissionModel = "FIXED_HEADCOUNT",
        });

        return Ok(staff);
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

public sealed class CreateStudioRentalInstructorRequest
{
    public string Name { get; set; } = "";
    public string? Phone { get; set; }
    public string? Email { get; set; }
}

public sealed class FinalizeStudioRentalClassRequest
{
    public int Headcount { get; set; }
}
