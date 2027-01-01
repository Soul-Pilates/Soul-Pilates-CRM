namespace SoulPilates.Modules.Administration.Contracts;

public interface IAdministrationImport
{
    Task<GlobalSettings?> ReadSettingsAsync(CancellationToken ct);
    Task ReplaceGlobalSettingsAsync(GlobalSettings item, CancellationToken ct);
    Task<bool> HasLegacySettingsAsync(CancellationToken ct);
    Task InsertLegacySettingsAsync(GlobalSettings settings, CancellationToken ct);
    Task InsertMonthlyAllocationOverrideAsync(MonthlyAllocationOverride item, CancellationToken ct);
    Task<MonthlyAllocationOverride?> FindOverrideAsync(int year, int month, CancellationToken ct);
}
