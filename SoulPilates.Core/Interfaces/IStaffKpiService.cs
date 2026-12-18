using SoulPilates.Core.DTOs;

namespace SoulPilates.Core.Interfaces;

public interface IStaffKpiService
{
    /// <summary>Staff eligible for the given type ("RECEPTION"/"INSTRUCTOR"), for the staff-picker dropdown.</summary>
    Task<List<StaffKpiEligibilityDto>> ListEligibleStaffAsync(string staffType, int year, int month, CancellationToken ct = default);

    Task<StaffKpiConfigDto> GetOrCreateConfigAsync(string staffId, string staffType, int year, int month, CancellationToken ct = default);

    Task<StaffKpiConfigDto> UpdateConfigAsync(UpdateStaffKpiConfigRequest request, CancellationToken ct = default);

    Task UpdateEligibilityAsync(UpdateStaffKpiEligibilityRequest request, CancellationToken ct = default);

    /// <summary>
    /// Applies every staff member's achieved KPI bonus for the month into the
    /// washout's payable rows (StaffPayable for regular staff, OwnerDistribution
    /// for owner-instructors) — called from AccountingService.ComputeMonthlyWashoutAsync.
    /// </summary>
    Task ApplyKpiBonusToPayablesAsync(int year, int month, CancellationToken ct = default);
}
