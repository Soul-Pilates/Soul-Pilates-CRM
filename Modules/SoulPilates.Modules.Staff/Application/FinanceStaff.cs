using MongoDB.Driver;
using SoulPilates.Modules.Staff.Contracts;

namespace SoulPilates.Modules.Staff.Application;

using Staff = SoulPilates.Modules.Staff.Contracts.Staff;

internal sealed class FinanceStaff(IMongoDatabase db) : IFinanceStaff
{
    private readonly IMongoCollection<Staff> _staff = db.GetCollection<Staff>("Staff");

    public async Task<Staff?> GetAsync(string id, CancellationToken ct = default) =>
        await _staff.Find(s => s.Id == id).FirstOrDefaultAsync(ct);

    public Task<List<Staff>> ListAsync(bool activeOnly) =>
        _staff.Find(s => !activeOnly || s.IsActive).ToListAsync();

    public Task<List<Staff>> ByIdsAsync(List<string> ids, CancellationToken ct) =>
        _staff.Find(s => ids.Contains(s.Id!)).ToListAsync(ct);

    public async Task<Staff?> ByNameAsync(string name) =>
        await _staff.Find(Builders<Staff>.Filter.Regex(s => s.Name,
            new MongoDB.Bson.BsonRegularExpression($"^{System.Text.RegularExpressions.Regex.Escape(name)}$", "i")))
            .FirstOrDefaultAsync();

    public Task<List<Staff>> RevenueSplitAsync() =>
        _staff.Find(s => s.CommissionModel == "REVENUE_SPLIT").ToListAsync();

    public Task<List<string>> ReceptionistNamesAsync() =>
        _staff.Find(s => s.Role == "RECEPTIONIST").Project(s => s.Name).ToListAsync();

    public async Task<Staff?> ReceptionistAsync(string id, CancellationToken ct) =>
        await _staff.Find(s => s.Id == id && s.Role == "RECEPTIONIST").FirstOrDefaultAsync(ct);

    public Task<List<Staff>> ReceptionistsAsync(List<string> logged, List<string> payable, CancellationToken ct) =>
        _staff.Find(s => s.Role == "RECEPTIONIST" && (s.IsActive || logged.Contains(s.Id!) || payable.Contains(s.Name)))
            .SortBy(s => s.Name).ToListAsync(ct);

    public async Task<MonthlyCommissionOverride?> OverrideAsync(string staffId, int year, int month) =>
        await db.GetCollection<MonthlyCommissionOverride>("MonthlyCommissionOverrides")
            .Find(o => o.StaffId == staffId && o.Year == year && o.Month == month).FirstOrDefaultAsync();

    public Task InsertOwnerAsync(Staff owner, CancellationToken ct) =>
        _staff.InsertOneAsync(owner, cancellationToken: ct);

    public Task ReplaceOwnerAsync(Staff owner, CancellationToken ct) =>
        _staff.ReplaceOneAsync(s => s.Id == owner.Id, owner, cancellationToken: ct);

    public Task<List<Staff>> ActiveByRolesAsync(string[] roles, CancellationToken ct) =>
        _staff.Find(s => s.IsActive && roles.Contains(s.Role)).ToListAsync(ct);

    public Task UpdateKpiEligibilityAsync(string id, bool? eligible, Dictionary<string, bool>? overrides, CancellationToken ct)
    {
        var update = Builders<Staff>.Update.Set(s => s.UpdatedAt, DateTime.UtcNow);
        if (eligible.HasValue) update = update.Set(s => s.KpiEligible, eligible.Value);
        if (overrides is not null) update = update.Set(s => s.KpiEligibilityByMonth, overrides);
        return _staff.UpdateOneAsync(s => s.Id == id, update, cancellationToken: ct);
    }
}
