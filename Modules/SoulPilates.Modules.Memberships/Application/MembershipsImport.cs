using MongoDB.Driver;
using SoulPilates.Modules.Memberships.Contracts;

namespace SoulPilates.Modules.Memberships.Application;

internal sealed class MembershipsImport(IMongoDatabase db) : IMembershipsImport
{
    private readonly IMongoCollection<ClientPackage> _clientPackages = db.GetCollection<ClientPackage>("ClientPackages");
    private readonly IMongoCollection<PackageLedgerLog> _packageLedgerLogs = db.GetCollection<PackageLedgerLog>("PackageLedgerLogs");

    public Task InsertClientPackageAsync(ClientPackage item, CancellationToken ct) =>
        _clientPackages.InsertOneAsync(item, cancellationToken: ct);

    public Task<ClientPackage?> FindPackageAsync(string id, CancellationToken ct) =>
        _clientPackages.Find(p => p.Id == id).FirstOrDefaultAsync(ct)!;

    public Task InsertLedgerAsync(IEnumerable<PackageLedgerLog> entries, CancellationToken ct) =>
        _packageLedgerLogs.InsertManyAsync(entries, cancellationToken: ct);
}
