using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SoulPilates.Core.Interfaces;

public interface IStaffService
{
    Task<IEnumerable<Staff>> GetAllStaffAsync();
    Task<Staff?> GetStaffByIdAsync(string id);
    Task<Staff> CreateStaffAsync(Staff staff);
    Task UpdateStaffAsync(string id, Staff staff);
    Task UpdateActiveStatusAsync(string id, bool isActive);
    Task UpdatePhotoUrlAsync(string id, string? photoUrl);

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

    // ── Monthly commission overrides ─────────────────────────────────────

    /// <summary>
    /// Returns all MonthlyCommissionOverride rows for the given staff member,
    /// ordered by Year DESC, Month DESC.
    /// </summary>
    Task<List<MonthlyCommissionOverride>> ListCommissionOverridesAsync(string staffId, CancellationToken ct = default);

    /// <summary>
    /// Creates or replaces the commission override for the given StaffId/Year/Month.
    /// Upsert keyed on (StaffId, Year, Month).
    /// </summary>
    Task<MonthlyCommissionOverride> UpsertCommissionOverrideAsync(MonthlyCommissionOverride payload, CancellationToken ct = default);

    /// <summary>Deletes the override row by id; no-op if missing.</summary>
    Task DeleteCommissionOverrideAsync(string id, CancellationToken ct = default);
}
