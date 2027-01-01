using StaffMember = SoulPilates.Modules.Staff.Contracts.Staff;
using SoulPilates.Modules.Identity.Contracts;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SoulPilates.Modules.Identity.Presentation;

/// <summary>
/// Profile management for the currently-authenticated user.
/// Accessible from the topbar avatar profile modal on any admin page.
/// </summary>
[ApiController]
[Route("api/me")]
[Authorize]
public class MeController : ControllerBase
{
    private readonly IUserProfiles _profiles;

    private readonly IStaffDirectory _staff;

    public MeController(IUserProfiles profiles, IStaffDirectory staff)
    {
        _profiles = profiles;
        _staff = staff;
    }

    // ── GET /api/me ────────────────────────────────────────────────
    /// <summary>Returns the current user's profile info.</summary>
    [HttpGet]
    public async Task<IActionResult> GetProfile()
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        var user = await _profiles.FindAsync(userId);
        if (user is null) return NotFound();

        // Resolve photo from linked Staff record (if any)
        string? photoUrl = null;
        var effectiveRole = string.IsNullOrWhiteSpace(user.Role) ? "Instructor" : user.Role;
        var staff = await ResolveLinkedStaffAsync(user);
        if (staff is not null)
        {
            photoUrl = staff.PhotoUrl;
            effectiveRole = MapStaffRoleToUserRole(staff.Role) ?? effectiveRole;
        }

        return Ok(new
        {
            id      = user.Id,
            name    = user.Name,
            email   = user.Email,
            role    = effectiveRole,
            staffId = user.StaffId,
            photoUrl,
        });
    }

    // ── PUT /api/me/name ───────────────────────────────────────────
    /// <summary>Update the current user's display name.</summary>
    [HttpPut("name")]
    public async Task<IActionResult> UpdateName([FromBody] UpdateNameRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return BadRequest(new { error = "Name is required." });

        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        if (!await _profiles.RenameAsync(userId, request.Name.Trim())) return NotFound();
        return NoContent();
    }

    // ── PUT /api/me/password ───────────────────────────────────────
    /// <summary>Change the current user's password (requires current password).</summary>
    [HttpPut("password")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.CurrentPassword))
            return BadRequest(new { error = "Current password is required." });
        if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length < 8)
            return BadRequest(new { error = "New password must be at least 8 characters." });

        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        var user = await _profiles.FindAsync(userId);
        if (user is null) return NotFound();

        // Verify current password
        if (!PasswordHasher.Verify(request.CurrentPassword, user.PasswordHash))
            return BadRequest(new { error = "Current password is incorrect." });

        await _profiles.SetPasswordAsync(userId, request.NewPassword);
        return NoContent();
    }

    // ── GET /api/me/dashboard ──────────────────────────────────────
    /// <summary>
    /// Returns the widget catalog the caller's role may see, plus their saved
    /// layout (or a sensible default when none is stored yet).
    /// </summary>
    [HttpGet("dashboard")]
    public async Task<IActionResult> GetDashboard()
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        var user = await _profiles.FindAsync(userId);
        if (user is null) return NotFound();

        var role = string.IsNullOrWhiteSpace(user.Role) ? "Instructor" : user.Role;
        var staff = await ResolveLinkedStaffAsync(user);
        if (staff is not null) role = MapStaffRoleToUserRole(staff.Role) ?? role;

        var catalog = DashboardWidgetCatalog.ForRole(role)
            .Select(w => new
            {
                id = w.Id,
                title = w.Title,
                category = w.Category,
                description = w.Description,
                defaultW = w.DefaultW,
                defaultH = w.DefaultH,
                minW = w.MinW,
                minH = w.MinH,
            }).ToList();

        var saved = await _profiles.GetLayoutAsync(userId);

        object widgets;
        if (saved is not null && saved.Widgets.Count > 0)
        {
            // Defence-in-depth: drop any placement the role is no longer allowed.
            widgets = saved.Widgets
                .Where(p => DashboardWidgetCatalog.IsAllowed(p.WidgetId, role))
                .Select(p => new { widgetId = p.WidgetId, x = p.X, y = p.Y, w = p.W, h = p.H })
                .ToList();
        }
        else
        {
            widgets = DashboardWidgetCatalog.DefaultLayoutFor(role)
                .Select(t => new { widgetId = t.WidgetId, x = t.X, y = t.Y, w = t.W, h = t.H })
                .ToList();
        }

        return Ok(new { role, catalog, widgets });
    }

    // ── PUT /api/me/dashboard ──────────────────────────────────────
    /// <summary>Persist the caller's dashboard layout (role-filtered server-side).</summary>
    [HttpPut("dashboard")]
    public async Task<IActionResult> SaveDashboard([FromBody] SaveDashboardRequest request)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        var user = await _profiles.FindAsync(userId);
        if (user is null) return NotFound();

        var role = string.IsNullOrWhiteSpace(user.Role) ? "Instructor" : user.Role;
        var staff = await ResolveLinkedStaffAsync(user);
        if (staff is not null) role = MapStaffRoleToUserRole(staff.Role) ?? role;

        // Only persist widgets the role is allowed to see — a tampered payload
        // can never grant access to a restricted metric.
        var placements = (request.Widgets ?? new())
            .Where(p => !string.IsNullOrWhiteSpace(p.WidgetId)
                        && DashboardWidgetCatalog.IsAllowed(p.WidgetId, role))
            .Select(p => new DashboardWidgetPlacement
            {
                WidgetId = p.WidgetId,
                X = p.X, Y = p.Y,
                W = System.Math.Max(1, p.W),
                H = System.Math.Max(1, p.H),
            })
            .ToList();

        await _profiles.SaveLayoutAsync(userId, placements);
        return NoContent();
    }

    // ── Helpers ─────────────────────────────────────────────────────

    private string? CurrentUserId()
    {
        var sub = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                  ?? User.FindFirst("sub")?.Value;
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }

    private async Task<StaffMember?> ResolveLinkedStaffAsync(User user)
    {
        if (!string.IsNullOrWhiteSpace(user.StaffId) && await _staff.GetAsync(user.StaffId) is { } linked)
            return linked;

        var staff = await _staff.FindByUserAsync(user.Id, user.Email);
        if (staff == null || string.IsNullOrWhiteSpace(staff.Id)) return null;

        var mappedRole = MapStaffRoleToUserRole(staff.Role) ?? user.Role ?? "Instructor";
        await _profiles.LinkAsync(user.Id!, staff.Id, mappedRole);

        if (string.IsNullOrWhiteSpace(staff.UserId) && !string.IsNullOrWhiteSpace(user.Id))
        {
            await _staff.SetUserIdAsync(staff.Id, user.Id);
            staff.UserId = user.Id;
        }

        user.StaffId = staff.Id;
        user.Role = mappedRole;
        return staff;
    }

    private static string? MapStaffRoleToUserRole(string? staffRole)
    {
        return (staffRole ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "RECEPTIONIST" => "Receptionist",
            "INSTRUCTOR" => "Instructor",
            "MANAGER" => "Manager",
            "OWNER" => "Owner",
            "ACCOUNTANT" => "Accountant",
            "SUPERADMIN" => "SuperAdmin",
            "FREELANCE" => "Freelance",
            _ => null,
        };
    }
}
