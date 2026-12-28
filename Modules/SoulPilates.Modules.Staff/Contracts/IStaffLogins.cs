namespace SoulPilates.Modules.Staff.Contracts;

public interface IStaffLogins : IStaffLoginManagement
{
    Task SyncUserAsync(string id, string? linkedUserId, string name, string role);
}

public interface IStaffLoginManagement
{
    /// <summary>
    /// P3-S09b — read the User-link status for a given staff row.
    /// Returns <see cref="StaffLoginDto.HasLogin"/> = false when no
    /// User has its StaffId pointing at this staff member.
    /// </summary>
    Task<StaffLoginDto> GetLoginStatusAsync(string staffId);

    /// <summary>
    /// P3-S09b — create a brand-new User with Role=Instructor and
    /// link it to the given staff row in a single operation.
    /// Returns null if the email is already taken or the staff row
    /// doesn't exist.
    /// </summary>
    Task<StaffLoginDto?> CreateLoginAsync(string staffId, CreateStaffLoginRequest request);

    /// <summary>
    /// P3-S09b — link an existing orphan User (one with StaffId == null
    /// and Role == "Instructor") to a Staff row. The complement to
    /// the startup linker for the case where email-match was ambiguous
    /// or simply different at startup.
    /// Returns null if the user can't be found or is already linked.
    /// </summary>
    Task<StaffLoginDto?> LinkExistingUserAsync(string staffId, LinkStaffLoginRequest request);

    /// <summary>
    /// Unlink the User currently attached to this Staff row.
    /// Clears Staff.UserId and User.StaffId on both sides.
    /// Returns true if a link existed and was removed, false if none existed.
    /// </summary>
    Task<bool> UnlinkLoginAsync(string staffId);

    /// <summary>
    /// Admin reset: set a new password on the User linked to this Staff and
    /// force a password change at next sign-in. Returns the linked login, or
    /// null when the staff member has no linked login.
    /// </summary>
    Task<StaffLoginDto?> ResetLoginPasswordAsync(string staffId, string newPassword);
}
