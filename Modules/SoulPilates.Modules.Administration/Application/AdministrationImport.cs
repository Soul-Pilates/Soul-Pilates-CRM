using MongoDB.Driver;
using SoulPilates.Modules.Administration.Contracts;

namespace SoulPilates.Modules.Administration.Application;

internal sealed class AdministrationImport(IMongoDatabase db) : IAdministrationImport
{
    private readonly IMongoCollection<GlobalSettings> _settings = db.GetCollection<GlobalSettings>("Settings");
    private readonly IMongoCollection<GlobalSettings> _legacySettings = db.GetCollection<GlobalSettings>("GlobalSettings");
    private readonly IMongoCollection<MonthlyAllocationOverride> _monthlyAllocationOverrides = db.GetCollection<MonthlyAllocationOverride>("MonthlyAllocationOverrides");

    public Task<GlobalSettings?> ReadSettingsAsync(CancellationToken ct) =>
        _settings.Find(_ => true).FirstOrDefaultAsync(ct)!;

    public Task ReplaceGlobalSettingsAsync(GlobalSettings item, CancellationToken ct) =>
        _settings.ReplaceOneAsync(x => x.Id == item.Id, item, cancellationToken: ct);

    public Task<bool> HasLegacySettingsAsync(CancellationToken ct) =>
        _legacySettings.Find(_ => true).AnyAsync(ct);

    public Task InsertLegacySettingsAsync(GlobalSettings settings, CancellationToken ct) =>
        _legacySettings.InsertOneAsync(settings, cancellationToken: ct);

    public Task InsertMonthlyAllocationOverrideAsync(MonthlyAllocationOverride item, CancellationToken ct) =>
        _monthlyAllocationOverrides.InsertOneAsync(item, cancellationToken: ct);

    public Task<MonthlyAllocationOverride?> FindOverrideAsync(int year, int month, CancellationToken ct) =>
        _monthlyAllocationOverrides.Find(o => o.Year == year && o.Month == month).FirstOrDefaultAsync(ct)!;
}
