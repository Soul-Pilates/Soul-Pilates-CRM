using MongoDB.Driver;
using SoulPilates.Modules.Accounting.Contracts;

namespace SoulPilates.Modules.Accounting.Application;

internal sealed class AccountingImport(IMongoDatabase db) : IAccountingImport
{
    private readonly IMongoCollection<Expense> _expenses = db.GetCollection<Expense>("Expenses");
    private readonly IMongoCollection<OwnerLoan> _ownerLoans = db.GetCollection<OwnerLoan>("OwnerLoans");
    private readonly IMongoCollection<OwnerProfile> _ownerProfiles = db.GetCollection<OwnerProfile>("OwnerProfiles");
    private readonly IMongoCollection<OwnerDistribution> _ownerDistributions = db.GetCollection<OwnerDistribution>("OwnerDistributions");
    private readonly IMongoCollection<MonthlyWashout> _monthlyWashouts = db.GetCollection<MonthlyWashout>("MonthlyWashouts");
    private readonly IMongoCollection<StaffPayable> _staffPayables = db.GetCollection<StaffPayable>("StaffPayables");

    public Task InsertExpenseAsync(Expense item, CancellationToken ct) =>
        _expenses.InsertOneAsync(item, cancellationToken: ct);

    public Task InsertOwnerLoanAsync(OwnerLoan item, CancellationToken ct) =>
        _ownerLoans.InsertOneAsync(item, cancellationToken: ct);

    public Task InsertOwnerProfileAsync(OwnerProfile item, CancellationToken ct) =>
        _ownerProfiles.InsertOneAsync(item, cancellationToken: ct);

    public Task InsertOwnerDistributionAsync(OwnerDistribution item, CancellationToken ct) =>
        _ownerDistributions.InsertOneAsync(item, cancellationToken: ct);

    public Task InsertMonthlyWashoutAsync(MonthlyWashout item, CancellationToken ct) =>
        _monthlyWashouts.InsertOneAsync(item, cancellationToken: ct);

    public Task<List<OwnerProfile>> ActiveOwnersAsync(CancellationToken ct) =>
        _ownerProfiles.Find(o => o.IsActiveOwner).ToListAsync(ct);

    public Task<bool> HasOwnerAsync(string staffId, CancellationToken ct) =>
        _ownerProfiles.Find(x => x.StaffId == staffId).AnyAsync(ct);

    public Task<bool> HasLoansAsync(CancellationToken ct) =>
        _ownerLoans.Find(_ => true).AnyAsync(ct);

    public Task<List<Expense>> ExpensesBetweenAsync(DateTime start, DateTime end, CancellationToken ct) =>
        _expenses.Find(e => e.DateIncurred >= start && e.DateIncurred <= end).ToListAsync(ct);

    public Task<MonthlyWashout?> FindWashoutAsync(int year, int month, CancellationToken ct) =>
        _monthlyWashouts.Find(w => w.Year == year && w.Month == month).FirstOrDefaultAsync(ct)!;

    public Task<OwnerDistribution?> FindDistributionAsync(string staffId, int year, int month, CancellationToken ct) =>
        _ownerDistributions.Find(d => d.OwnerStaffId == staffId && d.Year == year && d.Month == month).FirstOrDefaultAsync(ct)!;

    public Task ReplaceOwnerDistributionAsync(OwnerDistribution item, CancellationToken ct) =>
        _ownerDistributions.ReplaceOneAsync(x => x.Id == item.Id, item, cancellationToken: ct);

    public Task ReplaceMonthlyWashoutAsync(MonthlyWashout item, CancellationToken ct) =>
        _monthlyWashouts.ReplaceOneAsync(x => x.Id == item.Id, item, cancellationToken: ct);

    public async Task<long> RenamePayablesAsync(string pattern, string name, bool commit, CancellationToken ct)
    {
        var filter = Builders<StaffPayable>.Filter.Regex(p => p.StaffName, new MongoDB.Bson.BsonRegularExpression(pattern, "i"));
        var count = await _staffPayables.CountDocumentsAsync(filter, cancellationToken: ct);
        if (commit && count > 0)
            await _staffPayables.UpdateManyAsync(filter, Builders<StaffPayable>.Update.Set(p => p.StaffName, name), cancellationToken: ct);
        return count;
    }
}
