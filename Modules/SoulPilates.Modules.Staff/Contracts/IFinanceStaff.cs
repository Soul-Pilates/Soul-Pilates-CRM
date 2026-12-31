namespace SoulPilates.Modules.Staff.Contracts;

public interface IFinanceStaff
{
    Task<Staff?> GetAsync(string id, CancellationToken ct = default);
    Task<List<Staff>> ListAsync(bool activeOnly);
    Task<List<Staff>> ByIdsAsync(List<string> ids, CancellationToken ct);
    Task<Staff?> ByNameAsync(string name);
    Task<List<Staff>> RevenueSplitAsync();
    Task<List<string>> ReceptionistNamesAsync();
    Task<Staff?> ReceptionistAsync(string id, CancellationToken ct);
    Task<List<Staff>> ReceptionistsAsync(List<string> logged, List<string> payable, CancellationToken ct);
    Task<MonthlyCommissionOverride?> OverrideAsync(string staffId, int year, int month);
    Task InsertOwnerAsync(Staff owner, CancellationToken ct);
    Task ReplaceOwnerAsync(Staff owner, CancellationToken ct);
    Task<List<Staff>> ActiveByRolesAsync(string[] roles, CancellationToken ct);
    Task UpdateKpiEligibilityAsync(string id, bool? eligible, Dictionary<string, bool>? overrides, CancellationToken ct);
}
