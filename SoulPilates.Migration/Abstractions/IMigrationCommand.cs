using SoulPilates.Migration.Reporting;

namespace SoulPilates.Migration.Abstractions;

/// <summary>
/// One importer = one <see cref="IMigrationCommand"/>. The host wires args to the command
/// and prints the resulting <see cref="MigrationReport"/>.
/// </summary>
public interface IMigrationCommand
{
    /// <summary>Stable command keyword used on the CLI (e.g. <c>"clients"</c>).</summary>
    string Name { get; }

    /// <summary>One-line help string shown by <c>--help</c>.</summary>
    string Description { get; }

    /// <summary>
    /// Execute the importer.
    /// </summary>
    /// <param name="csvPath">
    /// Path to the input CSV. Resolved relative to the current working directory.
    /// May be null/empty for commands that don't read CSV (e.g. <c>ping</c>).
    /// </param>
    /// <param name="commit">
    /// When false (the safe default), the importer must not write to the primary collection
    /// nor to the <c>MigrationImportLog</c> sidecar. It still produces a full report.
    /// </param>
    /// <param name="ct">Cooperative cancellation.</param>
    Task<MigrationReport> RunAsync(string? csvPath, bool commit, CancellationToken ct);
}
