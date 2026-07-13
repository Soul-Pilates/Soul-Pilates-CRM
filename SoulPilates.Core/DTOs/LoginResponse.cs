namespace SoulPilates.Core.DTOs;

public class LoginResponse
{
    public string Token { get; set; } = null!;
    public string UserRole { get; set; } = null!;

    /// <summary>
    /// P3-S09 — populated when the authenticated <see cref="SoulPilates.Core.Entities.User"/>
    /// has <c>StaffId</c> set. Allows the frontend to stash the link
    /// in localStorage at login time without a separate <c>/me</c>
    /// roundtrip. Null for Admin/Owner accounts and for instructor
    /// users that the startup linker could not resolve.
    /// </summary>
    public string? StaffId { get; set; }

    /// <summary>
    /// When true, the user logged in with an admin-assigned initial password and
    /// must set a new password before accessing the portal. The frontend should
    /// redirect to the change-password screen instead of the dashboard.
    /// </summary>
    public bool MustChangePassword { get; set; }
}
