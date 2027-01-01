namespace SoulPilates.Modules.Staff.Contracts;

/// <summary>
/// P3-S09b — read-shape for the admin staff-form "Login access" section.
/// Tells the studio owner whether a Staff row has an associated User
/// login, and if so, the email so they can communicate the credentials.
/// </summary>
public class StaffLoginDto
{
    /// <summary>True iff a User row has its StaffId pointing at this Staff.</summary>
    public bool HasLogin { get; set; }
    public string? UserId { get; set; }
    public string? Email { get; set; }
}

/// <summary>
/// P3-S09b — POST /api/staff/{id}/login (create new login).
/// Mints a User with Role=Instructor and links StaffId in one step.
/// </summary>
public class CreateStaffLoginRequest
{
    public string Email { get; set; } = null!;
    public string Password { get; set; } = null!;
}

/// <summary>
/// P3-S09b — PUT /api/staff/{id}/login (link existing user).
/// Resolves an orphan instructor user (StaffId == null) and attaches
/// them to this Staff. Used when the studio created Staff and User
/// records separately and email-based auto-linking failed.
/// </summary>
public class LinkStaffLoginRequest
{
    public string Email { get; set; } = null!;
}

/// <summary>
/// PUT /api/staff/{id}/login/password (admin resets a staff member's password).
/// The user is forced to choose their own password at next sign-in.
/// </summary>
public class ResetStaffPasswordRequest
{
    public string NewPassword { get; set; } = null!;
}
