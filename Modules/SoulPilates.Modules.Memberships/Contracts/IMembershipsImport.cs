namespace SoulPilates.Modules.Memberships.Contracts;

public interface IMembershipsImport
{
    Task InsertClientPackageAsync(ClientPackage item, CancellationToken ct);
    Task<ClientPackage?> FindPackageAsync(string id, CancellationToken ct);
    Task InsertLedgerAsync(IEnumerable<PackageLedgerLog> entries, CancellationToken ct);
}
