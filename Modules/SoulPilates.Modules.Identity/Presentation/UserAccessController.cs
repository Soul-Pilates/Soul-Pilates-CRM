using SoulPilates.Modules.Identity.Contracts;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SoulPilates.Modules.Identity.Presentation;

/// <summary>
/// Backs the admin "Users &amp; Access" page. Lets an admin see every login
/// account and grant/revoke individual admin page modules per user
/// (<see cref="User.AllowedAdminModules"/>) — e.g. give one instructor the
/// Clients page without changing their role. Admin-only.
/// </summary>
[ApiController]
[Route("api/user-access")]
[Authorize(Roles = "Admin,SuperAdmin,Owner")]
public class UserAccessController : ControllerBase
{
    private readonly IUserProfiles _profiles;

    public UserAccessController(IUserProfiles profiles) => _profiles = profiles;

    /// <summary>The full catalog of grantable admin page modules.</summary>
    [HttpGet("modules")]
    public async Task<IActionResult> GetModules()
    {
        var mods = await _profiles.ModulesAsync();
        return Ok(mods.Select(m => new { key = m.Key, label = m.Label, path = m.Path }));
    }

    /// <summary>All login accounts with their role and per-user page access.</summary>
    [HttpGet]
    public async Task<IActionResult> GetUsers()
    {
        var callerId = User.FindFirstValue(System.Security.Claims.ClaimTypes.NameIdentifier);
        var users = await _profiles.ListAsync();
        return Ok(users
            .OrderBy(u => u.Role)
            .ThenBy(u => u.Name)
            .Select(u => new
            {
                id = u.Id,
                name = u.Name,
                email = u.Email,
                role = u.Role,
                staffId = u.StaffId,
                allowedAdminModules = u.AllowedAdminModules ?? new List<string>(),
                useCustomModuleAccess = u.UseCustomModuleAccess,
                isSelf = u.Id == callerId,
            }));
    }



    /// <summary>
    /// Set a user's exact admin-page access (custom-access mode). The provided
    /// list becomes the authoritative set — pages can be granted AND revoked.
    /// </summary>
    [HttpPut("{id}/modules")]
    public async Task<IActionResult> SetModules(string id, [FromBody] SetModulesRequest body)
    {
        // Self-lockout guard: you can't restrict your own account (you'd risk
        // losing the ability to fix access). Limit other accounts instead.
        var callerId = User.FindFirstValue(System.Security.Claims.ClaimTypes.NameIdentifier);
        if (id == callerId)
            return BadRequest(new { message = "You can't change your own access. Ask another admin." });

        // Validate against the real catalog so we never persist junk keys.
        var validKeys = (await _profiles.ModulesAsync())
            .Select(m => m.Key.Trim().ToLowerInvariant())
            .ToHashSet();

        var cleaned = (body.AllowedAdminModules ?? new List<string>())
            .Select(m => (m ?? string.Empty).Trim().ToLowerInvariant())
            .Where(m => validKeys.Contains(m))
            .Distinct()
            .ToList();

        if (!await _profiles.SetAccessAsync(id, cleaned)) return NotFound();
        // Note: the user must sign in again for changes to take effect (access is
        // baked into the JWT claims at login).
        return Ok(new { id, allowedAdminModules = cleaned, useCustomModuleAccess = true });
    }

    /// <summary>Revert a user to their role's default access (drops custom mode).</summary>
    [HttpPut("{id}/reset")]
    public async Task<IActionResult> ResetToRole(string id)
    {
        if (!await _profiles.SetAccessAsync(id, null)) return NotFound();
        return Ok(new { id, useCustomModuleAccess = false });
    }
}
