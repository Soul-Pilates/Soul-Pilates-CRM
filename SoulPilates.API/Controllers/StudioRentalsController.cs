using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using System.Linq;

namespace SoulPilates.API.Controllers;

[ApiController]
[Route("api/studio-rentals")]
[Authorize(Roles = "Admin,Receptionist,HeadInstructor,Manager,Owner,SuperAdmin")]
public class StudioRentalsController : ControllerBase
{
    private readonly IStudioRentalService _studioRentalService;
    private readonly ISchedulingService _schedulingService;
    private readonly ISettingsService _settingsService;
    private readonly IStaffService _staffService;

    public StudioRentalsController(
        IStudioRentalService studioRentalService,
        ISchedulingService schedulingService,
        ISettingsService settingsService,
        IStaffService staffService)
    {
        _studioRentalService = studioRentalService;
        _schedulingService = schedulingService;
        _settingsService = settingsService;
        _staffService = staffService;
    }

    [HttpGet("dashboard")]
    public async Task<IActionResult> GetDashboard([FromQuery] string? search, [FromQuery] int classLimit = 50)
    {
        return Ok(await _studioRentalService.GetDashboardAsync(search, classLimit));
    }

    [HttpGet("instructors")]
    public async Task<IActionResult> GetInstructors([FromQuery] string? search)
    {
        return Ok(await _studioRentalService.GetInstructorsAsync(search));
    }

    [HttpGet("classes")]
    public async Task<IActionResult> GetClasses([FromQuery] int limit = 50)
    {
        return Ok(await _studioRentalService.GetClassesAsync(limit));
    }

    [HttpGet("blueprints")]
    public async Task<IActionResult> GetBlueprints()
    {
        var items = await _schedulingService.GetAllBlueprintsAsync();
        return Ok(items.Where(b => b.IsFreelance));
    }

    [HttpGet("config")]
    public async Task<IActionResult> GetConfig(CancellationToken ct)
    {
        var settings = await _settingsService.GetAsync(ct);
        return Ok(new
        {
            settings.StudioRentalGroupPerHeadFee,
            settings.StudioRentalPrivatePerHeadFee,
            settings.StudioRentalGroupPackagePrice,
            settings.StudioRentalGroupPackageCredits,
            settings.StudioRentalPrivatePackagePrice,
            settings.StudioRentalPrivatePackageCredits,
        });
    }

    [HttpPost("instructors")]
    public async Task<IActionResult> CreateInstructor([FromBody] CreateStudioRentalInstructorRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return BadRequest(new { message = "Name is required." });

        var staff = await _staffService.CreateStaffAsync(new Staff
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
            var created = await _schedulingService.CreateFreelanceSessionAsync(session);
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
            var result = await _schedulingService.CompleteFreelanceSessionAsync(id, request.Headcount);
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
