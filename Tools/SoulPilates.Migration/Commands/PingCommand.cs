using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Reporting;
using SoulPilates.Migration.Tracking;

namespace SoulPilates.Migration.Commands;

/// <summary>
/// Smoke-test command: prints the database name + a small set of collection counts
/// so the operator can confirm the migration host wired up to the right MongoDB
/// before running anything destructive. Reads no CSV; never writes.
/// </summary>
internal sealed class PingCommand(
    IClientsImport clients,
    ICatalogImport catalog,
    IMigrationImportTracker tracker,
    string databaseName) : IMigrationCommand
{
    public string Name => "ping";

    public string Description => "Verifies MongoDB wiring: prints database + sample collection counts.";

    public async Task<MigrationReport> RunAsync(string? csvPath, bool commit, CancellationToken ct)
    {
        var report = new MigrationReport { CommandName = Name, Committed = false };

        try
        {
            var clientCount = await clients.CountClientsAsync(ct);
            var productCount = await catalog.CountProductsAsync(ct);
            var importLogCount = await tracker.CountAsync(ct);

            Console.WriteLine();
            Console.WriteLine($"  Database: {databaseName}");
            Console.WriteLine($"  Clients (existing rows): {clientCount}");
            Console.WriteLine($"  Products (existing rows): {productCount}");
            Console.WriteLine($"  MigrationImportLog (sidecar rows): {importLogCount}");
            Console.WriteLine();

            // Ping has no creates/updates/skips. Counters stay at zero by design.
        }
        catch (Exception ex)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error, $"MongoDB connection failed: {ex.Message}");
        }
        finally
        {
            report.FinishedAt = DateTime.UtcNow;
        }

        return report;
    }
}
