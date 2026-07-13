using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Reporting;
using SoulPilates.Services;

namespace SoulPilates.Migration.Commands;

/// <summary>
/// P2-S13 one-off: split each <see cref="Client.PhoneNumber"/> into a
/// (<see cref="Client.PhoneCountryCode"/>, national number) pair using
/// <see cref="PhoneSplitter.Split(string?)"/>. Idempotent — rows whose
/// <c>PhoneCountryCode</c> is already populated are skipped.
///
/// <para>
/// Side report: every distinct country-code prefix we observe (whether it
/// matched a known code or was guessed) is logged so the studio owner can
/// spot-check unfamiliar prefixes before committing.
/// </para>
///
/// <para>
/// Strategy:
/// <list type="number">
///   <item>Stream every Client row.</item>
///   <item>Skip rows where <c>PhoneCountryCode</c> is already non-null
///         (re-run safety).</item>
///   <item>Skip rows with null/empty <c>PhoneNumber</c>.</item>
///   <item>Apply <see cref="PhoneSplitter.Split(string?)"/>.</item>
///   <item>If the split yields a code, write back via
///         <c>UpdateOneAsync</c> setting both fields. (Never delete the
///         original; we always overwrite with the split result so re-runs
///         are no-ops.)</item>
/// </list>
/// </para>
/// </summary>
public sealed class SplitPhoneCommand : IMigrationCommand
{
    public string Name => "split-phones";
    public string Description => "P2-S13 one-off: split Client.PhoneNumber into (PhoneCountryCode, PhoneNumber).";

    private readonly MongoDbContext _db;

    public SplitPhoneCommand(MongoDbContext db)
    {
        _db = db;
    }

    public async Task<MigrationReport> RunAsync(string? csvPath, bool commit, CancellationToken ct)
    {
        var report = new MigrationReport { CommandName = Name, Committed = commit };

        var clients = _db.GetCollection<Client>("Clients");
        var all = await clients.Find(FilterDefinition<Client>.Empty).ToListAsync(ct);

        // Count of every distinct country code we end up writing — emitted
        // as Info issues at the end so the operator can review.
        var prefixCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var unsplittable = 0;

        int row = 0;
        foreach (var client in all)
        {
            row++;
            ct.ThrowIfCancellationRequested();

            // Already split: skip.
            if (!string.IsNullOrWhiteSpace(client.PhoneCountryCode))
            {
                report.Skipped++;
                continue;
            }

            // No phone at all: nothing to split.
            if (string.IsNullOrWhiteSpace(client.PhoneNumber))
            {
                report.Skipped++;
                continue;
            }

            var (cc, national) = PhoneSplitter.Split(client.PhoneNumber);

            if (cc == null || string.IsNullOrEmpty(national))
            {
                // Couldn't make sense of it — leave the row alone and surface a warning.
                unsplittable++;
                report.AddIssue(row, "PhoneNumber", MigrationIssueSeverity.Warning,
                    $"Client '{client.FullName}' (id={client.Id}): could not split phone '{client.PhoneNumber}'.");
                continue;
            }

            // Tally prefix occurrences (regardless of dry-run/commit).
            if (!prefixCounts.TryAdd(cc, 1)) prefixCounts[cc]++;

            if (commit)
            {
                var update = Builders<Client>.Update
                    .Set(c => c.PhoneCountryCode, cc)
                    .Set(c => c.PhoneNumber, national)
                    .Set(c => c.UpdatedAt, DateTime.UtcNow);
                await clients.UpdateOneAsync(c => c.Id == client.Id, update, cancellationToken: ct);
            }

            report.Updated++;
        }

        // Emit the per-prefix summary as Info issues (the report formatter
        // prints these inline).
        if (prefixCounts.Count > 0)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Info,
                $"Distinct country-code prefixes encountered ({prefixCounts.Count}):");
            foreach (var (cc, count) in prefixCounts)
            {
                report.AddIssue(0, null, MigrationIssueSeverity.Info,
                    $"   {cc} → {count} client(s)");
            }
        }

        if (unsplittable > 0)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Warning,
                $"{unsplittable} client(s) had a phone we couldn't parse — review the warnings above.");
        }

        if (!commit && report.Updated > 0)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Info,
                "Dry run — no Client rows were modified. Re-run with --commit to apply.");
        }

        report.FinishedAt = DateTime.UtcNow;
        return report;
    }
}
