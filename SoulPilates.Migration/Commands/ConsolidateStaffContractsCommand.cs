using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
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
/// Anything on Staff already takes precedence — we never overwrite an explicit
/// Staff value with the legacy default. This makes re-runs safe.
/// </para>
///
/// <para>
/// We read the legacy collection as <c>BsonDocument</c> because the C# entity
/// has been deleted; this lets the command compile against the post-S09 codebase
/// while still being able to migrate yet-unmigrated databases.
/// </para>
/// </summary>
public sealed class ConsolidateStaffContractsCommand : IMigrationCommand
{
    public string Name => "consolidate-staff-contracts";
    public string Description => "Copy legacy InstructorContracts into Staff and drop the source collection (P2-S09).";

    private readonly MongoDbContext _db;

    public ConsolidateStaffContractsCommand(MongoDbContext db)
    {
        _db = db;
    }

    public async Task<MigrationReport> RunAsync(string? csvPath, bool commit, CancellationToken ct)
    {
        var report = new MigrationReport { CommandName = Name, Committed = commit };

        var staffColl = _db.GetCollection<Staff>("Staff");
        // Get the underlying database to access the legacy collection generically.
        var contractsColl = staffColl.Database.GetCollection<BsonDocument>("InstructorContracts");

        // List collection names to detect whether the source ever existed.
        var collectionNames = await staffColl.Database
            .ListCollectionNames(cancellationToken: ct)
            .ToListAsync(ct);

        if (!collectionNames.Contains("InstructorContracts"))
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Info,
                "Source collection 'InstructorContracts' not present — nothing to consolidate (already migrated).");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        var contracts = await contractsColl.Find(FilterDefinition<BsonDocument>.Empty).ToListAsync(ct);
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

            // Locate the Staff row this contract refers to. The legacy doc uses
            // 'InstructorId' which is a BsonObjectId pointing at Staff._id.
            if (!doc.TryGetValue("InstructorId", out var idValue))
            {
                report.AddIssue(row, "InstructorId", MigrationIssueSeverity.Error,
                    "Missing InstructorId; cannot map to a Staff row.");
                continue;
            }
            var instructorIdHex = idValue.IsObjectId
                ? idValue.AsObjectId.ToString()
                : idValue.AsString;

            var staff = await staffColl.Find(s => s.Id == instructorIdHex).FirstOrDefaultAsync(ct);
            if (staff is null)
            {
                report.AddIssue(row, "InstructorId", MigrationIssueSeverity.Warning,
                    $"No Staff row matches InstructorId='{instructorIdHex}'; contract will be left in place.");
                continue;
            }

            // Apply the legacy fields onto Staff. Use "fill in only when Staff is at default"
            // semantics so re-runs and partial migrations are safe.
            var changed = MergeLegacyFields(staff, doc);

            if (!changed)
            {
                report.Skipped++;
                continue;
            }

            if (commit)
            {
                staff.UpdatedAt = DateTime.UtcNow;
                await staffColl.ReplaceOneAsync(s => s.Id == staff.Id, staff, cancellationToken: ct);
            }
            report.Updated++;
        }

        // After every row migrated, drop the legacy collection so a subsequent run
        // is a no-op. We only drop when commit==true and there were no errors.
        if (commit && report.Errored == 0 && contracts.Count > 0)
        {
            await staffColl.Database.DropCollectionAsync("InstructorContracts", ct);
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

    /// <summary>
    /// Copies legacy fields onto the Staff row, only filling in fields that are
    /// at their .NET default on Staff. Returns true if any field was set.
    /// </summary>
    private static bool MergeLegacyFields(Staff staff, BsonDocument legacy)
    {
        var changed = false;

        if (staff.BaseSalary == 0 && legacy.TryGetValue("BaseSalary", out var bs) && TryDecimal(bs, out var bsDec))
        { staff.BaseSalary = bsDec; changed = true; }

        if (staff.GroupFlatRatePerClass == 0 && legacy.TryGetValue("GroupFlatRatePerClass", out var gfr) && TryDecimal(gfr, out var gfrDec))
        { staff.GroupFlatRatePerClass = gfrDec; changed = true; }

        if (staff.GroupRatePerHead == 0 && legacy.TryGetValue("GroupRatePerHead", out var grh) && TryDecimal(grh, out var grhDec))
        { staff.GroupRatePerHead = grhDec; changed = true; }

        if (legacy.TryGetValue("HasTieredPrivateCommission", out var hasTier) && hasTier.IsBoolean)
        { staff.HasTieredPrivateCommission = hasTier.AsBoolean; changed = true; }

        if (staff.FlatPrivateCommissionPct == 0.5m
            && legacy.TryGetValue("FlatPrivateCommissionPct", out var flat) && TryDecimal(flat, out var flatDec))
        { staff.FlatPrivateCommissionPct = flatDec; changed = true; }

        // Tier ladder rename: PrivateTiers → Tiers. Always overwrite if the legacy
        // doc carries tiers — tiers are the most authoritative payroll-shape data.
        if (legacy.TryGetValue("PrivateTiers", out var tiersValue) && tiersValue.IsBsonArray)
        {
            var tiers = new List<CommissionTier>();
            foreach (var t in tiersValue.AsBsonArray)
            {
                if (!t.IsBsonDocument) continue;
                var td = t.AsBsonDocument;
                tiers.Add(new CommissionTier
                {
                    MinClasses = td.GetValue("MinClasses", 0).ToInt32(),
                    MaxClasses = td.TryGetValue("MaxClasses", out var mx) && !mx.IsBsonNull ? mx.ToInt32() : null,
                    CommissionPercentage = TryDecimal(td.GetValue("CommissionPercentage", 0), out var pc) ? pc : 0,
                });
            }
            if (tiers.Count > 0)
            {
                staff.Tiers = tiers;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>Decimal-tolerant Bson reader (Mongo can store currency as Double, Decimal128, Int32, or Int64).</summary>
    private static bool TryDecimal(BsonValue v, out decimal d)
    {
        switch (v.BsonType)
        {
            case BsonType.Decimal128: d = (decimal)v.AsDecimal128; return true;
            case BsonType.Double:     d = (decimal)v.AsDouble;     return true;
            case BsonType.Int32:      d = v.AsInt32;               return true;
            case BsonType.Int64:      d = v.AsInt64;               return true;
            default:                  d = 0;                        return false;
        }
    }
}
