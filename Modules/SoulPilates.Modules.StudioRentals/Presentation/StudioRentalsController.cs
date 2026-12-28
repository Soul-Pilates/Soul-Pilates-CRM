using SoulPilates.Modules.Staff.Contracts;
using StaffMember = SoulPilates.Modules.Staff.Contracts.Staff;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Modules.Administration.Contracts;
using SoulPilates.Modules.StudioRentals.Contracts;

namespace SoulPilates.Modules.StudioRentals.Presentation;

[ApiController]
[Route("api/studio-rentals")]
[Authorize(Roles = "Admin,Receptionist,HeadInstructor,Manager,Owner,SuperAdmin")]
public sealed class StudioRentalsController(
    IStudioRentalService rentals, ISettingsService settingsService, IStaffService staffService) : ControllerBase
{
    [HttpGet("dashboard")]
    public async Task<IActionResult> GetDashboard([FromQuery] string? search, [FromQuery] int classLimit = 50)
    {
        return Ok(await rentals.GetDashboardAsync(search, classLimit));
    }

    [HttpPost("instructors")]
    public async Task<IActionResult> CreateInstructor([FromBody] CreateStudioRentalInstructorRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return BadRequest(new { message = "Name is required." });

        var staff = await staffService.CreateStaffAsync(new StaffMember
        {
            Name = request.Name.Trim(),
            Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim(),
            Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim(),
            Role = "FREELANCE",
            CommissionModel = "FIXED_HEADCOUNT",
        });

        return Ok(staff);
    }

    [HttpGet("instructors")]
    public async Task<IActionResult> GetInstructors([FromQuery] string? search)
    {
        return Ok(await rentals.GetInstructorsAsync(search));
    }

    [HttpGet("classes")]
    public async Task<IActionResult> GetClasses([FromQuery] int limit = 50)
    {
        return Ok(await rentals.GetClassesAsync(limit));
    }

    [HttpGet("config")]
    public async Task<IActionResult> GetConfig(CancellationToken ct)
    {
        var settings = await settingsService.GetAsync(ct);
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
}
