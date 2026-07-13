using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.API.Controllers;

/// <summary>
/// Profile management for the currently-authenticated user.
/// Accessible from the topbar avatar profile modal on any admin page.
/// </summary>
[ApiController]
[Route("api/me")]
[Authorize]
public class MeController : ControllerBase
{
    private readonly MongoDbContext _db;

    public MeController(MongoDbContext db) => _db = db;

    // ── GET /api/me ────────────────────────────────────────────────
    /// <summary>Returns the current user's profile info.</summary>
    [HttpGet]
    public async Task<IActionResult> GetProfile()
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        var users = _db.GetCollection<User>("Users");
        var user = await users.Find(u => u.Id == userId).FirstOrDefaultAsync();
        if (user is null) return NotFound();

        // Resolve photo from linked Staff record (if any)
        string? photoUrl = null;
        if (!string.IsNullOrWhiteSpace(user.StaffId))
        {
            var staff = await _db.GetCollection<Staff>("Staff")
                .Find(s => s.Id == user.StaffId)
                .Project(s => s.PhotoUrl)
                .FirstOrDefaultAsync();
            photoUrl = staff;
        }

        return Ok(new
        {
            id      = user.Id,
            name    = user.Name,
            email   = user.Email,
            role    = user.Role,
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

        var users = _db.GetCollection<User>("Users");
        var result = await users.UpdateOneAsync(
            u => u.Id == userId,
            Builders<User>.Update.Set(u => u.Name, request.Name.Trim()));

        if (result.MatchedCount == 0) return NotFound();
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

        var users = _db.GetCollection<User>("Users");
        var user = await users.Find(u => u.Id == userId).FirstOrDefaultAsync();
        if (user is null) return NotFound();

        // Verify current password
        if (!Services.PasswordHasher.Verify(request.CurrentPassword, user.PasswordHash))
            return BadRequest(new { error = "Current password is incorrect." });

        // Hash new password and persist
        var newHash = Services.PasswordHasher.Hash(request.NewPassword);
        await users.UpdateOneAsync(
            u => u.Id == userId,
            Builders<User>.Update.Set(u => u.PasswordHash, newHash));

        return NoContent();
    }

    // ── Helpers ─────────────────────────────────────────────────────

    private string? CurrentUserId()
    {
        var sub = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                  ?? User.FindFirst("sub")?.Value;
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }
}

// ── DTOs ──────────────────────────────────────────────────────────────

public class UpdateNameRequest
{
    public string Name { get; set; } = null!;
}

public class ChangePasswordRequest
{
    public string CurrentPassword { get; set; } = null!;
    public string NewPassword { get; set; } = null!;
}
