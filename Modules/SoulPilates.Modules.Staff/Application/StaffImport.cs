using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Modules.Staff.Contracts;

namespace SoulPilates.Modules.Staff.Application;

using Staff = SoulPilates.Modules.Staff.Contracts.Staff;

internal sealed class StaffImport(IMongoDatabase db) : IStaffImport
{
    private readonly IMongoCollection<Staff> _staff = db.GetCollection<Staff>("Staff");
    private readonly IMongoCollection<StaffRateRevision> _staffRateRevisions = db.GetCollection<StaffRateRevision>("StaffRateRevisions");

    public Task InsertStaffAsync(Staff item, CancellationToken ct) =>
        _staff.InsertOneAsync(item, cancellationToken: ct);

    public Task ReplaceStaffAsync(Staff item, CancellationToken ct) =>
        _staff.ReplaceOneAsync(x => x.Id == item.Id, item, cancellationToken: ct);

    public Task<Staff?> FindByNameAsync(string name, CancellationToken ct) =>
        _staff.Find(s => s.Name == name).FirstOrDefaultAsync(ct)!;

    public Task<Staff?> FindByIdAsync(string id, CancellationToken ct) =>
        _staff.Find(s => s.Id == id).FirstOrDefaultAsync(ct)!;

    public Task<List<Staff>> ListStaffAsync(CancellationToken ct) =>
        _staff.Find(_ => true).ToListAsync(ct);

    public Task<List<StaffRateRevision>> ListRevisionsAsync(string staffId, CancellationToken ct) =>
        _staffRateRevisions.Find(r => r.StaffId == staffId).ToListAsync(ct);

    public async Task ReplaceRevisionsAsync(string staffId, IEnumerable<StaffRateRevision> revisions, CancellationToken ct)
    {
        await _staffRateRevisions.DeleteManyAsync(r => r.StaffId == staffId, ct);
        await _staffRateRevisions.InsertManyAsync(revisions, cancellationToken: ct);
    }

    public Task SetCommissionAsync(string id, string model, decimal salary, List<CommissionTier> tiers, CancellationToken ct) =>
        _staff.UpdateOneAsync(s => s.Id == id, Builders<Staff>.Update
            .Set(s => s.CommissionModel, model)
            .Set(s => s.BaseSalary, salary)
            .Set(s => s.HasTieredPrivateCommission, true)
            .Set(s => s.Tiers, tiers)
            .Set(s => s.UpdatedAt, DateTime.UtcNow), cancellationToken: ct);

    public Task RenameAsync(string id, string name, bool retire, CancellationToken ct)
    {
        var update = Builders<Staff>.Update.Set(s => s.Name, name).Set(s => s.UpdatedAt, DateTime.UtcNow);
        if (retire) update = update.Set(s => s.IsActive, false);
        return _staff.UpdateOneAsync(s => s.Id == id, update, cancellationToken: ct);
    }

    public async Task<List<ILegacyInstructorContract>?> ReadLegacyContractsAsync(CancellationToken ct)
    {
        var names = await db.ListCollectionNames(cancellationToken: ct).ToListAsync(ct);
        if (!names.Contains("InstructorContracts")) return null;
        var rows = await db.GetCollection<BsonDocument>("InstructorContracts").Find(_ => true).ToListAsync(ct);
        return rows.ConvertAll<ILegacyInstructorContract>(row => new LegacyInstructorContract(row));
    }

    public Task DropLegacyContractsAsync(CancellationToken ct) =>
        db.DropCollectionAsync("InstructorContracts", ct);

    public Task<long> CountRevisionsAsync(string id, CancellationToken ct) =>
        _staffRateRevisions.CountDocumentsAsync(x => x.StaffId == id, cancellationToken: ct);

    public Task ReassignRevisionsAsync(string oldId, string newId, string name, CancellationToken ct) =>
        _staffRateRevisions.UpdateManyAsync(x => x.StaffId == oldId,
            Builders<StaffRateRevision>.Update.Set(x => x.StaffId, newId).Set(x => x.StaffNameSnapshot, name), cancellationToken: ct);
}
