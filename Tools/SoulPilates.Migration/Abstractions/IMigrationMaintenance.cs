namespace SoulPilates.Migration.Abstractions;

internal interface IMigrationMaintenance
{
    Task<List<string>> ListCollectionsAsync(CancellationToken ct);
    Task DropAsync(string name, CancellationToken ct);
}
