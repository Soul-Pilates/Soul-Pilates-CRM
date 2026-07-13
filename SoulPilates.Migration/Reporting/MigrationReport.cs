namespace SoulPilates.Migration.Reporting;

/// <summary>
/// Severity of a single <see cref="MigrationIssue"/>. The host's exit code is
/// non-zero only when the report contains any <see cref="Error"/> entries.
/// </summary>
public enum MigrationIssueSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>
/// One row-level issue produced during an import. Importers should produce these
/// instead of throwing so a single bad row never aborts a batch run.
/// </summary>
public sealed record MigrationIssue(
    int Row,
    string? Field,
    MigrationIssueSeverity Severity,
    string Message);

/// <summary>
/// Aggregate report for one importer run. Counters double-as a deterministic
/// summary; <see cref="Issues"/> is the diagnostic detail.
/// </summary>
public sealed class MigrationReport
{
    /// <summary>Logical command label for the printed summary, e.g. <c>"clients"</c>.</summary>
    public string CommandName { get; init; } = string.Empty;

    /// <summary>True if the run actually wrote to Mongo. False for dry-runs.</summary>
    public bool Committed { get; init; }

    public int Created { get; set; }
    public int Updated { get; set; }
    public int Skipped { get; set; }
    public int Errored { get; set; }

    /// <summary>Total rows the CSV produced (creates + updates + skips + errors).</summary>
    public int Total => Created + Updated + Skipped + Errored;

    /// <summary>Detailed issues (capped only by importer choice; the host trims at print time).</summary>
    public List<MigrationIssue> Issues { get; } = new();

    public DateTime StartedAt { get; init; } = DateTime.UtcNow;

    public DateTime? FinishedAt { get; set; }

    /// <summary>
    /// Convenience: add a row-level issue and bump the right counter.
    /// </summary>
    public void AddIssue(int row, string? field, MigrationIssueSeverity severity, string message)
    {
        Issues.Add(new MigrationIssue(row, field, severity, message));
        if (severity == MigrationIssueSeverity.Error) Errored++;
    }

    /// <summary>Whether the run should be considered a hard failure for the host's exit code.</summary>
    public bool HasFatalIssues => Errored > 0;
}
