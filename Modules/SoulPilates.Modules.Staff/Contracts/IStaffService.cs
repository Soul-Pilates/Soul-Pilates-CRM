using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SoulPilates.Modules.Staff.Contracts;

public interface IStaffService : IStaffLoginManagement
{
    Task<IEnumerable<Staff>> GetAllStaffAsync();
    Task<Staff?> GetStaffByIdAsync(string id);
    Task<Staff> CreateStaffAsync(Staff staff);
    Task UpdateStaffAsync(string id, Staff staff);
    Task UpdateActiveStatusAsync(string id, bool isActive);
    Task UpdatePhotoUrlAsync(string id, string? photoUrl);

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
