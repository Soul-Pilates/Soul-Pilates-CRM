using MongoDB.Driver;
using SoulPilates.Modules.Payroll.Contracts;

namespace SoulPilates.Modules.Payroll.Application;

internal sealed class PayrollImport(IMongoDatabase db) : IPayrollImport
{
    private readonly IMongoCollection<PayrollRun> _payrollRuns = db.GetCollection<PayrollRun>("PayrollRuns");
    private readonly IMongoCollection<Bonus> _bonuses = db.GetCollection<Bonus>("Bonuses");

    public Task InsertPayrollRunAsync(PayrollRun item, CancellationToken ct) =>
        _payrollRuns.InsertOneAsync(item, cancellationToken: ct);

    public Task ReplacePayrollRunAsync(PayrollRun item, CancellationToken ct) =>
        _payrollRuns.ReplaceOneAsync(x => x.Id == item.Id, item, cancellationToken: ct);

    public Task<List<PayrollRun>> ListRunsAsync(CancellationToken ct) =>
        _payrollRuns.Find(_ => true).ToListAsync(ct);

    public Task<PayrollRun?> FindRunAsync(DateTime start, DateTime end, CancellationToken ct) =>
        _payrollRuns.Find(p => p.PeriodStart == start && p.PeriodEnd <= end).FirstOrDefaultAsync(ct)!;

    public Task<long> CountBonusesAsync(string id, CancellationToken ct) =>
        _bonuses.CountDocumentsAsync(x => x.RecipientStaffId == id, cancellationToken: ct);

    public Task ReassignBonusesAsync(string oldId, string newId, string name, CancellationToken ct) =>
        _bonuses.UpdateManyAsync(x => x.RecipientStaffId == oldId,
            Builders<Bonus>.Update.Set(x => x.RecipientStaffId, newId).Set(x => x.RecipientStaffName, name), cancellationToken: ct);
}
