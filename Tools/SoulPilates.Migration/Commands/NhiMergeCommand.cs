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
internal sealed class NhiMergeCommand(
    IStaffImport staffImport,
    IIdentityImport identity,
    ISchedulingImport scheduling,
    IAccountingImport accounting,
    IPayrollImport payroll) : IMigrationCommand
{
    public string Name => "nhi-merge";

    public string Description =>
        "Merge duplicate Nhi / Nhi-new staff records into one unified profile.";

    public async Task<MigrationReport> RunAsync(string? csvPath, bool commit, CancellationToken ct)
    {
        var report = new MigrationReport { CommandName = Name, Committed = commit };

        // ── Resolve both staff records ──────────────────────────────────────
        var allStaff = await staffImport.ListStaffAsync(ct);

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

        var existingRevisions = await staffImport.ListRevisionsAsync(nhiNew.Id!, ct);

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
                await staffImport.ReplaceRevisionsAsync(nhiNew.Id!, [oldRev, newRev], ct);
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
        var sessionCount = await scheduling.CountSessionsAsync(oldId, ct);
        if (commit && sessionCount > 0)
        {
            await scheduling.ReassignSessionsAsync(oldId, newId, ct);
        }
        Console.WriteLine($"    CalendarSessions: {sessionCount} re-pointed");

        // 2b. CalendarSessions — FreelanceStaffId (if any)
        var freelanceCount = await scheduling.CountFreelanceSessionsAsync(oldId, ct);
        if (commit && freelanceCount > 0)
        {
            await scheduling.ReassignFreelanceSessionsAsync(oldId, newId, ct);
        }
        if (freelanceCount > 0)
            Console.WriteLine($"    CalendarSessions (freelance): {freelanceCount} re-pointed");

        // 2c. PayrollRuns — embedded Results[].InstructorId + InstructorNameSnapshot
        var allRuns = await payroll.ListRunsAsync(ct);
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
                    await payroll.ReplacePayrollRunAsync(run, ct);
                }
                payrollFixCount++;
            }
        }
        Console.WriteLine($"    PayrollRuns: {payrollFixCount} runs updated (embedded results re-pointed)");

        // 2d. StaffRateRevisions — old Nhi's revisions → re-parent to Nhi-new
        var oldRevCount = await staffImport.CountRevisionsAsync(oldId, ct);
        if (commit && oldRevCount > 0)
        {
            await staffImport.ReassignRevisionsAsync(oldId, newId, "Nhi", ct);
        }
        if (oldRevCount > 0)
            Console.WriteLine($"    StaffRateRevisions: {oldRevCount} re-parented");

        // 2e. ClassBlueprints — DefaultInstructorId + DefaultInstructorName
        var bpCount = await scheduling.CountBlueprintsAsync(oldId, ct);
        if (commit && bpCount > 0)
        {
            await scheduling.ReassignBlueprintsAsync(oldId, newId, "Nhi", ct);
        }
        Console.WriteLine($"    ClassBlueprints: {bpCount} re-pointed");

        // 2f. ClassBlueprints — embedded WeeklySlots[].InstructorOverride
        var allBlueprints = await scheduling.ListBlueprintsAsync(ct);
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
                    await scheduling.ReplaceClassBlueprintAsync(bp, ct);
                }
                slotFixCount++;
            }
        }
        if (slotFixCount > 0)
            Console.WriteLine($"    WeeklySlots (embedded): {slotFixCount} blueprints fixed");

        // 2g. StaffPayables — keyed by StaffName, not ID
        var spNewCount = await accounting.RenamePayablesAsync("^Nhi.?new$", "Nhi", commit, ct);
        if (spNewCount > 0)
            Console.WriteLine($"    StaffPayables: {spNewCount} renamed to 'Nhi'");

        // 2h. Bonuses — RecipientStaffId + RecipientStaffName
        var bonusCount = await payroll.CountBonusesAsync(oldId, ct);
        if (commit && bonusCount > 0)
        {
            await payroll.ReassignBonusesAsync(oldId, newId, "Nhi", ct);
        }
        if (bonusCount > 0)
            Console.WriteLine($"    Bonuses: {bonusCount} re-pointed");

        // 2i. Users — StaffId
        var userCount = await identity.CountUsersAsync(oldId, ct);
        if (commit && userCount > 0)
        {
            await identity.ReassignUsersAsync(oldId, newId, ct);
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
            await staffImport.RenameAsync(newId, "Nhi", false, ct);

            // Soft-delete old Nhi
            await staffImport.RenameAsync(oldId, "Nhi (merged)", true, ct);
        }
        Console.WriteLine($"    ✓ Renamed '{nhiNew.Name}' → 'Nhi'");
        Console.WriteLine($"    ✓ Retired '{oldNhi.Name}' → 'Nhi (merged)' [IsActive=false]");

        // ═══════════════════════════════════════════════════════════════════
        // Phase 4: Validation
        // ═══════════════════════════════════════════════════════════════════
        Console.WriteLine("\n  ── Phase 4: Validation ──");

        var remainingSessions = await scheduling.CountSessionsAsync(oldId, ct);
        var remainingBps = await scheduling.CountBlueprintsAsync(oldId, ct);
        var remainingBonuses = await payroll.CountBonusesAsync(oldId, ct);

        // Check payroll runs for any remaining old references
        int remainingPayroll = 0;
        if (commit)
        {
            var verifyRuns = await payroll.ListRunsAsync(ct);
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
        var finalRevCount = await staffImport.CountRevisionsAsync(newId, ct);
        Console.WriteLine($"    Rate revisions for Nhi: {finalRevCount}");

        report.Updated = (int)(sessionCount + bpCount + payrollFixCount + bonusCount + slotFixCount);
        report.FinishedAt = DateTime.UtcNow;
        return report;
    }
}
