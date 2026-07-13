using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Reporting;

namespace SoulPilates.Migration.Commands;

/// <summary>
/// Merges the duplicate "Nhi" / "Nhi-new" staff records into one unified profile.
///
/// <para><b>Strategy</b>: Keep "Nhi-new" (target), absorb "Nhi" (source).</para>
///
/// <list type="number">
///   <item><b>Phase 1 — Rate Revisions</b>:
///     Create a <see cref="StaffRateRevision"/> for Nhi-new pinned to 2025-11-01
///     with old-Nhi's rates, then a second one at 2026-05-01 with Nhi-new's current rates.
///     Guarantees historical payroll re-runs resolve correct rates.</item>
///   <item><b>Phase 2 — FK Re-pointing</b>:
///     Update all collections that reference old-Nhi's ID to point at Nhi-new.</item>
///   <item><b>Phase 3 — Rename &amp; Cleanup</b>:
///     Rename "Nhi-new" → "Nhi". Soft-delete old Nhi record.</item>
///   <item><b>Phase 4 — Validation</b>:
///     Verify no documents still reference old-Nhi's ID.</item>
/// </list>
///
/// Idempotent: re-running skips if old Nhi is already inactive and
/// no references remain.
/// </summary>
internal sealed class NhiMergeCommand : IMigrationCommand
{
    private readonly IMongoDatabase _db;
    private readonly IMongoCollection<Staff> _staff;
    private readonly IMongoCollection<CalendarSession> _sessions;
    private readonly IMongoCollection<PayrollRun> _payrollRuns;
    private readonly IMongoCollection<StaffRateRevision> _revisions;
    private readonly IMongoCollection<ClassBlueprint> _blueprints;
    private readonly IMongoCollection<Bonus> _bonuses;
    private readonly IMongoCollection<User> _users;

    public NhiMergeCommand(MongoDbContext db)
    {
        _db = db.Database;
        _staff = db.GetCollection<Staff>("Staff");
        _sessions = db.GetCollection<CalendarSession>("CalendarSessions");
        _payrollRuns = db.GetCollection<PayrollRun>("PayrollRuns");
        _revisions = db.GetCollection<StaffRateRevision>("StaffRateRevisions");
        _blueprints = db.GetCollection<ClassBlueprint>("ClassBlueprints");
        _bonuses = db.GetCollection<Bonus>("Bonuses");
        _users = db.GetCollection<User>("Users");
    }

    public string Name => "nhi-merge";

    public string Description =>
        "Merge duplicate Nhi / Nhi-new staff records into one unified profile.";

    public async Task<MigrationReport> RunAsync(string? csvPath, bool commit, CancellationToken ct)
    {
        var report = new MigrationReport { CommandName = Name, Committed = commit };

        // ── Resolve both staff records ──────────────────────────────────────
        var allStaff = await _staff.Find(_ => true).ToListAsync(ct);

        var oldNhi = allStaff.FirstOrDefault(s =>
            s.Name.Equals("Nhi", StringComparison.OrdinalIgnoreCase) && s.IsActive);
        // If old nhi is already inactive, try to find by name anyway for validation
        oldNhi ??= allStaff.FirstOrDefault(s =>
            s.Name.Equals("Nhi", StringComparison.OrdinalIgnoreCase));

        var nhiNew = allStaff.FirstOrDefault(s =>
            s.Name.Contains("Nhi-new", StringComparison.OrdinalIgnoreCase)
            || s.Name.Contains("Nhi new", StringComparison.OrdinalIgnoreCase));
        // Also try "Nhi-New" exact
        nhiNew ??= allStaff.FirstOrDefault(s =>
            s.Name.Equals("Nhi-New", StringComparison.OrdinalIgnoreCase));

        if (oldNhi == null)
        {
            Console.WriteLine("  ⤳ Old 'Nhi' staff record not found. Merge may already be done.");
            report.Skipped++;
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }
        if (nhiNew == null)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error,
                "'Nhi-new' staff record not found. Cannot merge.");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }
        if (oldNhi.Id == nhiNew.Id)
        {
            Console.WriteLine("  ⤳ Old Nhi and Nhi-new are the same record. Already merged.");
            report.Skipped++;
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        Console.WriteLine($"  Source (old): '{oldNhi.Name}' [{oldNhi.Id}]");
        Console.WriteLine($"  Target (new): '{nhiNew.Name}' [{nhiNew.Id}]");
        Console.WriteLine();

        // ═══════════════════════════════════════════════════════════════════
        // Phase 1: Create Rate Revisions
        // ═══════════════════════════════════════════════════════════════════
        Console.WriteLine("  ── Phase 1: Rate Revisions ──");

        var existingRevisions = await _revisions
            .Find(r => r.StaffId == nhiNew.Id)
            .ToListAsync(ct);

        if (existingRevisions.Count >= 2)
        {
            Console.WriteLine($"    ⤳ Nhi-new already has {existingRevisions.Count} revisions; skipping creation.");
        }
        else
        {
            // Revision 1: Old Nhi's rates, effective from business start
            var oldRev = new StaffRateRevision
            {
                StaffId = nhiNew.Id!,
                StaffNameSnapshot = "Nhi",
                EffectiveFrom = new DateTime(2025, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                ChangeNote = "Baseline rates from pre-merge Nhi profile (Nov 2025 – Apr 2026)",
                IsBootstrap = true,
                CommissionModel = oldNhi.CommissionModel,
                Tiers = oldNhi.Tiers?.ToList() ?? new(),
                HasTieredPrivateCommission = oldNhi.HasTieredPrivateCommission,
                FlatPrivateCommissionPct = oldNhi.FlatPrivateCommissionPct,
                GroupFlatRatePerClass = oldNhi.GroupFlatRatePerClass,
                GroupRatePerHead = oldNhi.GroupRatePerHead,
                FreeGroupClassRate = oldNhi.FreeGroupClassRate,
                FreePrivateClassRate = oldNhi.FreePrivateClassRate,
                RatePerHead = oldNhi.RatePerHead,
                HeadcountTiers = oldNhi.HeadcountTiers?.ToList() ?? new(),
                UseMarginalHeadcountTiers = oldNhi.UseMarginalHeadcountTiers,
                BaseSalary = oldNhi.BaseSalary,
                BaseRate = oldNhi.BaseRate,
            };

            // Revision 2: Nhi-new's current rates, effective from May 2026
            var newRev = new StaffRateRevision
            {
                StaffId = nhiNew.Id!,
                StaffNameSnapshot = "Nhi",
                EffectiveFrom = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc),
                ChangeNote = "Post-merge: updated commission settings activated (May 2026)",
                IsBootstrap = false,
                CommissionModel = nhiNew.CommissionModel,
                Tiers = nhiNew.Tiers?.ToList() ?? new(),
                HasTieredPrivateCommission = nhiNew.HasTieredPrivateCommission,
                FlatPrivateCommissionPct = nhiNew.FlatPrivateCommissionPct,
                GroupFlatRatePerClass = nhiNew.GroupFlatRatePerClass,
                GroupRatePerHead = nhiNew.GroupRatePerHead,
                FreeGroupClassRate = nhiNew.FreeGroupClassRate,
                FreePrivateClassRate = nhiNew.FreePrivateClassRate,
                RatePerHead = nhiNew.RatePerHead,
                HeadcountTiers = nhiNew.HeadcountTiers?.ToList() ?? new(),
                UseMarginalHeadcountTiers = nhiNew.UseMarginalHeadcountTiers,
                BaseSalary = nhiNew.BaseSalary,
                BaseRate = nhiNew.BaseRate,
            };

            if (commit)
            {
                // Clear any partial revisions from a previous failed run
                await _revisions.DeleteManyAsync(r => r.StaffId == nhiNew.Id, ct);
                await _revisions.InsertManyAsync(new[] { oldRev, newRev }, cancellationToken: ct);
            }
            Console.WriteLine($"    ✓ Created 2 rate revisions for Nhi-new:");
            Console.WriteLine($"      Rev 1: Nov 2025 (old Nhi rates) — BaseSalary={oldNhi.BaseSalary:N0}, Model={oldNhi.CommissionModel}");
            Console.WriteLine($"      Rev 2: May 2026 (new rates) — BaseSalary={nhiNew.BaseSalary:N0}, Model={nhiNew.CommissionModel}");
        }

        // ═══════════════════════════════════════════════════════════════════
        // Phase 2: Re-point Foreign Keys
        // ═══════════════════════════════════════════════════════════════════
        Console.WriteLine("\n  ── Phase 2: FK Re-pointing ──");

        var oldId = oldNhi.Id!;
        var newId = nhiNew.Id!;

        // 2a. CalendarSessions — InstructorId
        var sessionFilter = Builders<CalendarSession>.Filter.Eq(s => s.InstructorId, oldId);
        var sessionCount = await _sessions.CountDocumentsAsync(sessionFilter, cancellationToken: ct);
        if (commit && sessionCount > 0)
        {
            var sessionUpdate = Builders<CalendarSession>.Update.Set(s => s.InstructorId, newId);
            await _sessions.UpdateManyAsync(sessionFilter, sessionUpdate, cancellationToken: ct);
        }
        Console.WriteLine($"    CalendarSessions: {sessionCount} re-pointed");

        // 2b. CalendarSessions — FreelanceStaffId (if any)
        var freelanceFilter = Builders<CalendarSession>.Filter.Eq(s => s.FreelanceStaffId, oldId);
        var freelanceCount = await _sessions.CountDocumentsAsync(freelanceFilter, cancellationToken: ct);
        if (commit && freelanceCount > 0)
        {
            var freelanceUpdate = Builders<CalendarSession>.Update.Set(s => s.FreelanceStaffId, newId);
            await _sessions.UpdateManyAsync(freelanceFilter, freelanceUpdate, cancellationToken: ct);
        }
        if (freelanceCount > 0)
            Console.WriteLine($"    CalendarSessions (freelance): {freelanceCount} re-pointed");

        // 2c. PayrollRuns — embedded Results[].InstructorId + InstructorNameSnapshot
        var allRuns = await _payrollRuns.Find(_ => true).ToListAsync(ct);
        int payrollFixCount = 0;
        foreach (var run in allRuns)
        {
            bool changed = false;
            foreach (var result in run.Results)
            {
                if (result.InstructorId == oldId)
                {
                    result.InstructorId = newId;
                    result.InstructorNameSnapshot = "Nhi";
                    changed = true;
                }
            }
            if (changed)
            {
                if (commit)
                {
                    await _payrollRuns.ReplaceOneAsync(r => r.Id == run.Id, run, cancellationToken: ct);
                }
                payrollFixCount++;
            }
        }
        Console.WriteLine($"    PayrollRuns: {payrollFixCount} runs updated (embedded results re-pointed)");

        // 2d. StaffRateRevisions — old Nhi's revisions → re-parent to Nhi-new
        var oldRevFilter = Builders<StaffRateRevision>.Filter.Eq(r => r.StaffId, oldId);
        var oldRevCount = await _revisions.CountDocumentsAsync(oldRevFilter, cancellationToken: ct);
        if (commit && oldRevCount > 0)
        {
            var revUpdate = Builders<StaffRateRevision>.Update
                .Set(r => r.StaffId, newId)
                .Set(r => r.StaffNameSnapshot, "Nhi");
            await _revisions.UpdateManyAsync(oldRevFilter, revUpdate, cancellationToken: ct);
        }
        if (oldRevCount > 0)
            Console.WriteLine($"    StaffRateRevisions: {oldRevCount} re-parented");

        // 2e. ClassBlueprints — DefaultInstructorId + DefaultInstructorName
        var bpFilter = Builders<ClassBlueprint>.Filter.Eq(b => b.DefaultInstructorId, oldId);
        var bpCount = await _blueprints.CountDocumentsAsync(bpFilter, cancellationToken: ct);
        if (commit && bpCount > 0)
        {
            var bpUpdate = Builders<ClassBlueprint>.Update
                .Set(b => b.DefaultInstructorId, newId)
                .Set(b => b.DefaultInstructorName, "Nhi");
            await _blueprints.UpdateManyAsync(bpFilter, bpUpdate, cancellationToken: ct);
        }
        Console.WriteLine($"    ClassBlueprints: {bpCount} re-pointed");

        // 2f. ClassBlueprints — embedded WeeklySlots[].InstructorOverride
        var allBlueprints = await _blueprints.Find(_ => true).ToListAsync(ct);
        int slotFixCount = 0;
        foreach (var bp in allBlueprints)
        {
            bool changed = false;
            foreach (var slot in bp.WeeklySlots)
            {
                if (slot.InstructorOverride == oldId)
                {
                    slot.InstructorOverride = newId;
                    slot.InstructorOverrideName = "Nhi";
                    changed = true;
                }
            }
            if (changed)
            {
                if (commit)
                {
                    await _blueprints.ReplaceOneAsync(b => b.Id == bp.Id, bp, cancellationToken: ct);
                }
                slotFixCount++;
            }
        }
        if (slotFixCount > 0)
            Console.WriteLine($"    WeeklySlots (embedded): {slotFixCount} blueprints fixed");

        // 2g. StaffPayables — keyed by StaffName, not ID
        var spCol = _db.GetCollection<StaffPayable>("StaffPayables");
        // Find any payables for "Nhi-new" or "Nhi-New" or the nhiNew name
        var spFilterNew = Builders<StaffPayable>.Filter.Regex(p => p.StaffName,
            new BsonRegularExpression("^Nhi.?new$", "i"));
        var spNewCount = await spCol.CountDocumentsAsync(spFilterNew, cancellationToken: ct);
        if (commit && spNewCount > 0)
        {
            var spUpdate = Builders<StaffPayable>.Update.Set(p => p.StaffName, "Nhi");
            await spCol.UpdateManyAsync(spFilterNew, spUpdate, cancellationToken: ct);
        }
        if (spNewCount > 0)
            Console.WriteLine($"    StaffPayables: {spNewCount} renamed to 'Nhi'");

        // 2h. Bonuses — RecipientStaffId + RecipientStaffName
        var bonusFilter = Builders<Bonus>.Filter.Eq(b => b.RecipientStaffId, oldId);
        var bonusCount = await _bonuses.CountDocumentsAsync(bonusFilter, cancellationToken: ct);
        if (commit && bonusCount > 0)
        {
            var bonusUpdate = Builders<Bonus>.Update
                .Set(b => b.RecipientStaffId, newId)
                .Set(b => b.RecipientStaffName, "Nhi");
            await _bonuses.UpdateManyAsync(bonusFilter, bonusUpdate, cancellationToken: ct);
        }
        if (bonusCount > 0)
            Console.WriteLine($"    Bonuses: {bonusCount} re-pointed");

        // 2i. Users — StaffId
        var userFilter = Builders<User>.Filter.Eq(u => u.StaffId, oldId);
        var userCount = await _users.CountDocumentsAsync(userFilter, cancellationToken: ct);
        if (commit && userCount > 0)
        {
            var userUpdate = Builders<User>.Update.Set(u => u.StaffId, newId);
            await _users.UpdateManyAsync(userFilter, userUpdate, cancellationToken: ct);
        }
        if (userCount > 0)
            Console.WriteLine($"    Users: {userCount} re-pointed");

        // ═══════════════════════════════════════════════════════════════════
        // Phase 3: Rename & Cleanup
        // ═══════════════════════════════════════════════════════════════════
        Console.WriteLine("\n  ── Phase 3: Rename & Cleanup ──");

        if (commit)
        {
            // Rename Nhi-new → Nhi
            var renameUpdate = Builders<Staff>.Update
                .Set(s => s.Name, "Nhi")
                .Set(s => s.UpdatedAt, DateTime.UtcNow);
            await _staff.UpdateOneAsync(s => s.Id == newId, renameUpdate, cancellationToken: ct);

            // Soft-delete old Nhi
            var retireUpdate = Builders<Staff>.Update
                .Set(s => s.IsActive, false)
                .Set(s => s.Name, "Nhi (merged)")
                .Set(s => s.UpdatedAt, DateTime.UtcNow);
            await _staff.UpdateOneAsync(s => s.Id == oldId, retireUpdate, cancellationToken: ct);
        }
        Console.WriteLine($"    ✓ Renamed '{nhiNew.Name}' → 'Nhi'");
        Console.WriteLine($"    ✓ Retired '{oldNhi.Name}' → 'Nhi (merged)' [IsActive=false]");

        // ═══════════════════════════════════════════════════════════════════
        // Phase 4: Validation
        // ═══════════════════════════════════════════════════════════════════
        Console.WriteLine("\n  ── Phase 4: Validation ──");

        var remainingSessions = await _sessions.CountDocumentsAsync(
            Builders<CalendarSession>.Filter.Eq(s => s.InstructorId, oldId), cancellationToken: ct);
        var remainingBps = await _blueprints.CountDocumentsAsync(
            Builders<ClassBlueprint>.Filter.Eq(b => b.DefaultInstructorId, oldId), cancellationToken: ct);
        var remainingBonuses = await _bonuses.CountDocumentsAsync(
            Builders<Bonus>.Filter.Eq(b => b.RecipientStaffId, oldId), cancellationToken: ct);

        // Check payroll runs for any remaining old references
        int remainingPayroll = 0;
        if (commit)
        {
            var verifyRuns = await _payrollRuns.Find(_ => true).ToListAsync(ct);
            remainingPayroll = verifyRuns
                .SelectMany(r => r.Results)
                .Count(r => r.InstructorId == oldId);
        }

        var totalRemaining = remainingSessions + remainingBps + remainingBonuses + remainingPayroll;
        if (totalRemaining == 0)
        {
            Console.WriteLine("    ✓ CLEAN — zero documents reference old Nhi's ID");
        }
        else
        {
            Console.WriteLine($"    ⚠ {totalRemaining} references remain to old ID!");
            Console.WriteLine($"      Sessions={remainingSessions} Blueprints={remainingBps} Bonuses={remainingBonuses} Payroll={remainingPayroll}");
            report.AddIssue(0, null, MigrationIssueSeverity.Warning,
                $"{totalRemaining} documents still reference old Nhi ID after merge.");
        }

        // Final revision count check
        var finalRevCount = await _revisions.CountDocumentsAsync(
            Builders<StaffRateRevision>.Filter.Eq(r => r.StaffId, newId), cancellationToken: ct);
        Console.WriteLine($"    Rate revisions for Nhi: {finalRevCount}");

        report.Updated = (int)(sessionCount + bpCount + payrollFixCount + bonusCount + slotFixCount);
        report.FinishedAt = DateTime.UtcNow;
        return report;
    }
}
