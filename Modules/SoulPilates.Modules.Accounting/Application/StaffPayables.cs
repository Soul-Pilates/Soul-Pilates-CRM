using MongoDB.Driver;
using SoulPilates.Modules.Accounting.Contracts;

namespace SoulPilates.Modules.Accounting.Application;

internal sealed class StaffPayables(IMongoDatabase db) : IStaffPayables
{
    private readonly IMongoCollection<StaffPayable> _rows = db.GetCollection<StaffPayable>("StaffPayables");

    public async Task<StaffPayable?> FindAsync(int year, int month, string name, CancellationToken ct) =>
        await _rows.Find(x => x.Year == year && x.Month == month && x.StaffName == name).FirstOrDefaultAsync(ct);

    public Task<List<StaffPayable>> ListAsync(int year, int month, CancellationToken ct) =>
        _rows.Find(x => x.Year == year && x.Month == month).ToListAsync(ct);

    public Task<List<string>> NamesAsync(int year, int month, CancellationToken ct) =>
        _rows.Find(x => x.Year == year && x.Month == month).Project(x => x.StaffName).ToListAsync(ct);

    public async Task SaveAsync(StaffPayable row, bool insert, CancellationToken ct)
    {
        if (insert) await _rows.InsertOneAsync(row, cancellationToken: ct);
        else await _rows.ReplaceOneAsync(x => x.Id == row.Id, row, cancellationToken: ct);
    }
}
