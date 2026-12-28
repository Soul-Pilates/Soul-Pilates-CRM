using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Reporting;

namespace SoulPilates.Migration.Commands;

/// <summary>
/// P2-S09 one-off: consolidate the legacy <c>InstructorContracts</c> collection
/// into the corresponding <see cref="Staff"/> rows, then drop the source
/// collection so future code can rely on Staff as the single source of truth.
///
/// <para>
/// Field mapping (legacy → Staff):
/// <list type="bullet">
///   <item><c>BaseSalary</c> → <c>BaseSalary</c></item>
///   <item><c>GroupFlatRatePerClass</c> → <c>GroupFlatRatePerClass</c></item>
///   <item><c>GroupRatePerHead</c> → <c>GroupRatePerHead</c></item>
///   <item><c>HasTieredPrivateCommission</c> → <c>HasTieredPrivateCommission</c></item>
///   <item><c>FlatPrivateCommissionPct</c> → <c>FlatPrivateCommissionPct</c></item>
///   <item><c>PrivateTiers</c> → <c>Tiers</c> (renamed)</item>
/// </list>
/// The Staff module interprets legacy values and applies commission tiers.
/// </para>
/// </summary>
public sealed class ConsolidateStaffContractsCommand(IStaffImport staffImport) : IMigrationCommand
{
    public string Name => "consolidate-staff-contracts";
    public string Description => "Copy legacy InstructorContracts into Staff and drop the source collection (P2-S09).";

    public async Task<MigrationReport> RunAsync(string? csvPath, bool commit, CancellationToken ct)
    {
        var report = new MigrationReport { CommandName = Name, Committed = commit };

        var contracts = await staffImport.ReadLegacyContractsAsync(ct);
        if (contracts == null)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Info,
                "Source collection 'InstructorContracts' not present — nothing to consolidate (already migrated).");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        if (contracts.Count == 0)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Info,
                "Source collection 'InstructorContracts' is empty.");
        }

        int row = 0;
        foreach (var doc in contracts)
        {
            row++;
            ct.ThrowIfCancellationRequested();

            if (doc.InstructorId is not { } instructorIdHex)
            {
                report.AddIssue(row, "InstructorId", MigrationIssueSeverity.Error,
                    "Missing or invalid InstructorId. Cannot map to a Staff row.");
                continue;
            }

            var staff = await staffImport.FindByIdAsync(instructorIdHex, ct);
            if (staff is null)
            {
                report.AddIssue(row, "InstructorId", MigrationIssueSeverity.Error,
                    $"No Staff row matches InstructorId='{instructorIdHex}'; contract will be left in place.");
                continue;
            }

            // Apply the legacy fields onto Staff. Use "fill in only when Staff is at default"
            // semantics so re-runs and partial migrations are safe.
            var changed = doc.MergeInto(staff);

            if (!changed)
            {
                report.Skipped++;
                continue;
            }

            if (commit)
            {
                staff.UpdatedAt = DateTime.UtcNow;
                await staffImport.ReplaceStaffAsync(staff, ct);
            }
            report.Updated++;
        }

        // After every row migrated, drop the legacy collection so a subsequent run
        // is a no-op. We only drop when commit==true and there were no errors.
        if (commit && report.Errored == 0 && contracts.Count > 0)
        {
            await staffImport.DropLegacyContractsAsync(ct);
            report.AddIssue(0, null, MigrationIssueSeverity.Info,
                "Dropped legacy 'InstructorContracts' collection.");
        }
        else if (!commit && contracts.Count > 0)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Info,
                "Dry run — legacy collection NOT dropped. Re-run with --commit to finalize.");
        }

        report.FinishedAt = DateTime.UtcNow;
        return report;
    }
}
