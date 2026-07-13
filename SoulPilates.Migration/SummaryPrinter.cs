using SoulPilates.Migration.Reporting;

namespace SoulPilates.Migration;

/// <summary>
/// Renders an end-of-run summary block: one fixed-width counter table and at most
/// 25 issues. Designed for terminals 80–120 columns wide.
/// </summary>
internal static class SummaryPrinter
{
    private const int MaxIssuesShown = 25;

    public static void Print(MigrationReport report)
    {
        var duration = (report.FinishedAt ?? DateTime.UtcNow) - report.StartedAt;

        Console.WriteLine();
        Console.WriteLine("  ----------------------------------------------------------");
        Console.WriteLine($"  Summary — {report.CommandName}  ({(report.Committed ? "COMMITTED" : "dry-run")})");
        Console.WriteLine("  ----------------------------------------------------------");
        Console.WriteLine($"    Created : {report.Created,6}");
        Console.WriteLine($"    Updated : {report.Updated,6}");
        Console.WriteLine($"    Skipped : {report.Skipped,6}");
        Console.WriteLine($"    Errored : {report.Errored,6}");
        Console.WriteLine($"    Total   : {report.Total,6}");
        Console.WriteLine($"    Time    : {duration.TotalSeconds:0.00}s");
        Console.WriteLine("  ----------------------------------------------------------");

        if (report.Issues.Count == 0)
        {
            Console.WriteLine("  No issues recorded.");
            Console.WriteLine();
            return;
        }

        Console.WriteLine($"  Issues (showing first {Math.Min(MaxIssuesShown, report.Issues.Count)} of {report.Issues.Count}):");
        Console.WriteLine();

        foreach (var issue in report.Issues.Take(MaxIssuesShown))
        {
            var rowLabel = issue.Row > 0 ? $"row {issue.Row,4}" : "      —";
            var fieldLabel = string.IsNullOrEmpty(issue.Field) ? "" : $" [{issue.Field}]";
            Console.WriteLine($"    {SeverityTag(issue.Severity)} {rowLabel}{fieldLabel}: {issue.Message}");
        }

        if (report.Issues.Count > MaxIssuesShown)
        {
            Console.WriteLine($"    ... and {report.Issues.Count - MaxIssuesShown} more (truncated).");
        }

        Console.WriteLine();
    }

    private static string SeverityTag(MigrationIssueSeverity sev) => sev switch
    {
        MigrationIssueSeverity.Error => "[ERR ]",
        MigrationIssueSeverity.Warning => "[WARN]",
        MigrationIssueSeverity.Info => "[INFO]",
        _ => "[?   ]",
    };
}
