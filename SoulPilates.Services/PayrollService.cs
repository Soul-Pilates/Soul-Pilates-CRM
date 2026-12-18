using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using System.Linq;
using System.Collections.Generic;

namespace SoulPilates.Services;

/// <summary>
/// P2-S09 rewrite: payroll is computed exclusively from <see cref="Staff"/> rows,
/// resolved via the immutable <see cref="StaffRateRevision"/> ledger as of the
/// period end-date. The live <see cref="Staff"/> document remains for non-rate
/// metadata (photo, bio, contact) but is never read for rate math.
///
/// <para>
/// Algorithm per instructor (matches the legacy spreadsheet):
/// <list type="number">
///   <item>Pull all <c>COMPLETED</c> calendar sessions for the period.</item>
///   <item>Group by instructor; skip instructors without a staff row.</item>
///   <item>Resolve the rate revision that was in force at <c>periodEnd</c>
///   via <see cref="IStaffRateRevisionService.ResolveAsOfAsync"/>. This is the
///   sole source of truth for the rate sheet — re-running an old month after
///   a rate edit therefore reproduces the original rates.</item>
///   <item>For each <b>group</b> session: add <c>GroupFlatRatePerClass</c> + <c>GroupRatePerHead × Bookings</c>.</item>
///   <item>For each <b>private</b> session: accumulate the fractional package value drawn down by attendees.</item>
///   <item>Resolve the private commission rate via tier lookup (or flat fallback) and apply.</item>
///   <item>Add <c>BaseSalary</c> for the period to the total.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Idempotency.</b> Each call to <see cref="CalculatePayrollAsync"/> upserts
/// a single row keyed on <c>(PeriodStart, PeriodEnd)</c>. A unique index in the
/// constructor enforces this at the DB level so two parallel admin clicks can
/// never produce duplicates that <c>AccountingService</c> would then sum.
/// </para>
///
/// <para>
/// Tier resolution is a strict <c>[Min, Max]</c> match against the <em>private class count</em>.
/// Empty <c>Tiers</c> falls back to <c>FlatPrivateCommissionPct</c>;
/// when <c>HasTieredPrivateCommission</c> is false the flat rate is used unconditionally.
/// </para>
/// </summary>
public class PayrollService : IPayrollService
{
    private readonly IMongoCollection<Staff> _staff;
    private readonly IMongoCollection<CalendarSession> _sessions;
    private readonly IMongoCollection<Attendance> _attendances;
    private readonly IMongoCollection<ClientPackage> _clientPackages;
    private readonly IMongoCollection<PayrollRun> _payrollRuns;
    private readonly IMongoCollection<MonthlyCommissionOverride> _commissionOverrides;
    private readonly IMongoCollection<Invoice> _invoices;
    private readonly IStaffRateRevisionService _revisions;

    public PayrollService(MongoDbContext dbContext, IStaffRateRevisionService revisions)
    {
        _staff = dbContext.GetCollection<Staff>("Staff");
        _sessions = dbContext.GetCollection<CalendarSession>("CalendarSessions");
        _attendances = dbContext.GetCollection<Attendance>("Attendances");
        _clientPackages = dbContext.GetCollection<ClientPackage>("ClientPackages");
        _payrollRuns = dbContext.GetCollection<PayrollRun>("PayrollRuns");
        _commissionOverrides = dbContext.GetCollection<MonthlyCommissionOverride>("MonthlyCommissionOverrides");
        _invoices = dbContext.GetCollection<Invoice>("Invoices");
        _revisions = revisions;

        // Unique compound index on (PeriodStart, PeriodEnd). Combined with the
        // upsert-by-period logic in CalculatePayrollAsync, this is what
        // prevents two concurrent admin clicks from producing two PayrollRun
        // rows that AccountingService would then double-count.
        //
        // Pre-existing duplicates would prevent index creation — if that ever
        // happens in prod, the operator runs the cleanup migration in
        // SoulPilates.Migration first. For a fresh deploy this is a no-op.
        var keys = Builders<PayrollRun>.IndexKeys
            .Ascending(p => p.PeriodStart)
            .Ascending(p => p.PeriodEnd);
        _payrollRuns.Indexes.CreateOne(new CreateIndexModel<PayrollRun>(keys,
            new CreateIndexOptions { Unique = true, Name = "ux_period" }));
    }

    public async Task<PayrollRun> CalculatePayrollAsync(DateTime start, DateTime end)
    {
        // Look up any prior row so we can upsert by (PeriodStart, PeriodEnd)
        // and preserve the original CreatedAt across recomputes.
        var existing = await _payrollRuns
            .Find(p => p.PeriodStart == start && p.PeriodEnd == end)
            .FirstOrDefaultAsync();

        var run = new PayrollRun
        {
            Id = existing?.Id,
            PeriodStart = start,
            PeriodEnd = end,
            RunDate = DateTime.UtcNow,
            CreatedAt = existing?.CreatedAt ?? DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };

        // Only include COMPLETED sessions for payroll calculations.
        // The SessionCompletionBackgroundService auto-transitions past-due
        // SCHEDULED sessions to COMPLETED (had attendees) or NO_SHOW (empty).
        // We pay commissions only for COMPLETED sessions — classes that actually
        // happened with at least one arrived attendee.
        var sessions = await _sessions
            .Find(s => s.StartTime >= start && s.StartTime <= end
                    && s.Status == "COMPLETED"
                    && s.Origin != "BLOCK")
            .ToListAsync();

        // Group by instructor up-front so we make at most one Staff lookup per person.
        foreach (var group in sessions.GroupBy(s => s.InstructorId))
        {
            var instructorId = group.Key;
            if (string.IsNullOrEmpty(instructorId)) continue;

            var staff = await _staff.Find(s => s.Id == instructorId).FirstOrDefaultAsync();
            if (staff is null) continue;

            // Not yet employed this period — no pay.
            if (staff.EmploymentStartDate.HasValue && end < staff.EmploymentStartDate.Value) continue;

            // Resolve the in-force rate revision for the period END. Using End
            // (not Start) matches what a payroll clerk expects — "pay people
            // under whatever rate was in effect when the month closed". The
            // revision service lazily bootstraps a baseline if there is no
            // revision yet (legacy staff rows), so the result is never null
            // for an existing staff member.
            var revision = await _revisions.ResolveAsOfAsync(staff.Id!, end);

            // Monthly commission override takes precedence over the revision.
            revision = await ApplyCommissionOverrideAsync(staff.Id!, end, revision);

            var result = await AggregateInstructorAsync(staff, revision, group.ToList());
            run.Results.Add(result);
        }

        // ── Revenue-split commission pass ───────────────────────────────
        // Some staff (e.g. an owner-operator) earn a % of the studio's TOTAL
        // monthly revenue rather than per-class commission. The rate can be
        // tiered on that revenue (e.g. 4% under 100M, 5% at/over). These people
        // may not teach at all, so they won't appear in the session loop above —
        // process them here from the month's paid revenue.
        var revenueSplitStaff = await _staff
            .Find(s => s.CommissionModel == "REVENUE_SPLIT")
            .ToListAsync();

        // ── Marketing commission pass ────────────────────────────────────
        // Additive tiered % of studio revenue, stacked on top of whatever the
        // person already earns (class commission, owner revenue-split, etc).
        // Works for any active staff member regardless of CommissionModel —
        // unlike the revenue-split pass above, it never replaces anything.
        var marketingCommissionStaff = await _staff
            .Find(s => s.IsActive && s.MarketingCommissionTiers.Count > 0)
            .ToListAsync();

        if (revenueSplitStaff.Count > 0 || marketingCommissionStaff.Count > 0)
        {
            // Commission is on studio revenue only — the "VAT (online only)" fee
            // is a pass-through surcharge, so exclude OnlineFeeAmount from the base.
            var monthlyRevenue = (await _invoices
                .Find(i => i.IssueDate >= start && i.IssueDate <= end && i.Status == "PAID")
                .ToListAsync()).Sum(i => i.TotalNet - i.OnlineFeeAmount);

            foreach (var staff in revenueSplitStaff)
            {
                // Not yet employed this period — no commission.
                if (staff.EmploymentStartDate.HasValue && end < staff.EmploymentStartDate.Value) continue;

                decimal pct;
                if (staff.RevenueCommissionTiers is { Count: > 0 } rtiers)
                {
                    pct = ResolveRevenueTierPct(rtiers, monthlyRevenue);
                }
                else
                {
                    pct = NormalizeCommissionPct(staff.BaseRate);
                }

                var commission = monthlyRevenue * pct;

                var existingResult = run.Results.FirstOrDefault(r => r.InstructorId == staff.Id);
                if (existingResult != null)
                {
                    existingResult.RevenueCommissionEarnings += commission;
                    existingResult.TotalPay += commission;
                }
                else
                {
                    // Create the result even when commission is 0 — the owner
                    // still draws their base salary this month.
                    var rev = await _revisions.ResolveAsOfAsync(staff.Id!, end);
                    rev = await ApplyCommissionOverrideAsync(staff.Id!, end, rev);
                    var r = await AggregateInstructorAsync(staff, rev, new List<CalendarSession>());
                    r.RevenueCommissionEarnings = commission;
                    r.TotalPay += commission;
                    if (r.TotalPay != 0m) run.Results.Add(r);
                }
            }

            foreach (var staff in marketingCommissionStaff)
            {
                if (staff.EmploymentStartDate.HasValue && end < staff.EmploymentStartDate.Value) continue;

                var pct = ResolveRevenueTierPct(staff.MarketingCommissionTiers, monthlyRevenue);
                var commission = monthlyRevenue * pct;

                var existingResult = run.Results.FirstOrDefault(r => r.InstructorId == staff.Id);
                if (existingResult != null)
                {
                    existingResult.MarketingCommissionEarnings += commission;
                    existingResult.TotalPay += commission;
                }
                else
                {
                    var rev = await _revisions.ResolveAsOfAsync(staff.Id!, end);
                    rev = await ApplyCommissionOverrideAsync(staff.Id!, end, rev);
                    var r = await AggregateInstructorAsync(staff, rev, new List<CalendarSession>());
                    r.MarketingCommissionEarnings = commission;
                    r.TotalPay += commission;
                    if (r.TotalPay != 0m) run.Results.Add(r);
                }
            }
        }

        run.TotalPayroll = run.Results.Sum(r => r.TotalPay);

        if (existing is null)
        {
            await _payrollRuns.InsertOneAsync(run);
        }
        else
        {
            await _payrollRuns.ReplaceOneAsync(p => p.Id == existing.Id, run);
        }

        return run;
    }

    /// <summary>
    /// P3-S10 — live per-instructor recalc for the instructor self-service portal.
    /// Reuses the same <see cref="AggregateInstructorAsync"/> helper as the admin
    /// payroll path so the two surfaces never drift. **Deliberately does NOT
    /// persist a <see cref="PayrollRun"/> row** — the instructor portal would
    /// otherwise pollute the audit history on every dashboard refresh.
    ///
    /// <para>
    /// Reads rates from the in-force revision as-of <paramref name="end"/> so
    /// the portal's tier-progress meter matches what the admin payroll path
    /// would compute for the same window — including for historical months.
    /// </para>
    /// </summary>
    public async Task<InstructorPayrollResult?> CalculateForInstructorAsync(
        string staffId, DateTime start, DateTime end)
    {
        if (string.IsNullOrWhiteSpace(staffId)) return null;

        var staff = await _staff.Find(s => s.Id == staffId).FirstOrDefaultAsync();
        if (staff is null) return null;

        var revision = await _revisions.ResolveAsOfAsync(staff.Id!, end);

        // Monthly commission override takes precedence over the revision.
        revision = await ApplyCommissionOverrideAsync(staff.Id!, end, revision);

        // Pull only this instructor's COMPLETED sessions — must mirror
        // the admin payroll path exactly (Status == "COMPLETED") so the
        // instructor portal never shows a different number from the
        // admin washout. SCHEDULED/NO_SHOW sessions must be excluded;
        // they haven't happened yet (or were empty) and should not
        // contribute to the earnings total.
        var sessions = await _sessions
            .Find(s => s.InstructorId == staffId
                    && s.StartTime >= start
                    && s.StartTime <= end
                    && s.Status == "COMPLETED"
                    && s.Origin != "BLOCK")
            .ToListAsync();

        // Always return a result (even with zero sessions) so the portal
        // can show "0 classes · $0 earned this month" rather than a 404.
        // Base salary still applies even when no classes have been taught.
        return await AggregateInstructorAsync(staff, revision, sessions);
    }

    /// <summary>
    /// Private helper used by both the admin payroll path and the
    /// per-instructor portal path. Encapsulates the exact aggregation
    /// rules so the two surfaces cannot drift.
    ///
    /// <para>
    /// The <paramref name="rates"/> argument is the in-force
    /// <see cref="StaffRateRevision"/>. When it's null (legacy callers or
    /// a deleted staff member), we fall back to the live <c>Staff</c> values
    /// — this is the only place the live values are still trusted, and it
    /// only matters for the absolute first run after deploy.
    /// </para>
    /// </summary>
    private async Task<InstructorPayrollResult> AggregateInstructorAsync(
        Staff staff, StaffRateRevision? rates, IReadOnlyList<CalendarSession> sessions)
    {
        // ── Snapshot the rate sheet onto the result up front ─────────────
        // Even if the calculation below short-circuits (e.g. zero sessions),
        // the snapshot makes the per-instructor row self-describing.
        var result = new InstructorPayrollResult
        {
            InstructorId = staff.Id!,
            InstructorNameSnapshot = staff.Name ?? string.Empty,
            RateRevisionId = rates?.Id,
            CommissionModelSnapshot = rates?.CommissionModel ?? staff.CommissionModel,
            BaseSalarySnapshot = rates?.BaseSalary ?? staff.BaseSalary,
            GroupFlatRatePerClassSnapshot = rates?.GroupFlatRatePerClass ?? staff.GroupFlatRatePerClass,
            GroupRatePerHeadSnapshot = rates?.GroupRatePerHead ?? staff.GroupRatePerHead,
            RatePerHeadSnapshot = rates?.RatePerHead ?? staff.RatePerHead,
            PrivateRatePerHeadSnapshot = rates?.PrivateRatePerHead ?? staff.PrivateRatePerHead,
            HasTieredPrivateCommissionSnapshot = rates?.HasTieredPrivateCommission ?? staff.HasTieredPrivateCommission,
            FlatPrivateCommissionPctSnapshot = rates?.FlatPrivateCommissionPct ?? staff.FlatPrivateCommissionPct,
            UseMarginalHeadcountTiersSnapshot = rates?.UseMarginalHeadcountTiers ?? staff.UseMarginalHeadcountTiers,
            TiersSnapshot = (rates?.Tiers ?? staff.Tiers).Select(t => new CommissionTier
            {
                MinClasses = t.MinClasses,
                MaxClasses = t.MaxClasses,
                CommissionPercentage = t.CommissionPercentage,
            }).ToList(),
            HeadcountTiersSnapshot = (rates?.HeadcountTiers ?? staff.HeadcountTiers).Select(h => new HeadcountPayoutTier
            {
                MinStudents = h.MinStudents,
                MaxStudents = h.MaxStudents,
                RatePerStudent = h.RatePerStudent,
            }).ToList(),
            PrivateHeadcountTiersSnapshot = (rates?.PrivateHeadcountTiers ?? staff.PrivateHeadcountTiers).Select(h => new HeadcountPayoutTier
            {
                MinStudents = h.MinStudents,
                MaxStudents = h.MaxStudents,
                RatePerStudent = h.RatePerStudent,
            }).ToList(),

            BaseSalaryAmount = rates?.BaseSalary ?? staff.BaseSalary,
        };

        // ── Aggregate session-level earnings ───────────────────────────
        // Private fractional revenue is summed *raw* here, then the commission
        // rate is applied below once we know the class count for tier resolution.
        //
        // For PERCENTAGE_TIERED group classes, we also accumulate raw group revenue
        // so the tiered commission can be applied at the end.
        decimal privateRawRevenue = 0;
        decimal groupRawRevenue = 0;
        int totalClassesWithAttendees = 0;
        // Historical spreadsheet imports carry the exact per-class commission on
        // each attendance (ImportedCommissionAmount) — the studio's real rates were
        // manually negotiated per month, so they can't be recomputed. We total
        // these verbatim and fold them in AFTER the tier logic (which would
        // otherwise overwrite PrivateClassEarnings for PERCENTAGE_TIERED).
        decimal importedGroupComm = 0;
        decimal importedPrivateComm = 0;
        // Per-session admin commission overrides. Like imported commissions these
        // are verbatim amounts folded in AFTER the tier math (below) so the
        // PERCENTAGE_TIERED pass can't overwrite them.
        decimal overrideGroupComm = 0;
        decimal overridePrivateComm = 0;
        foreach (var session in sessions)
        {
            // Load attendances that actually showed up (CHECKED_IN or ARRIVED)
            // — the frontend sets "ARRIVED" via the status dropdown, but some
            // legacy code paths set "CHECKED_IN" directly. Accept both.
            var rawArrivedAttendances = await _attendances
                .Find(a => a.CalendarSessionId == session.Id
                        && (a.Status == "CHECKED_IN" || a.Status == "ARRIVED")
                        && a.Status != "CANCELLED")
                .ToListAsync();

            // SPM-113 — money: an arrival only counts toward the instructor's
            // commission if the attendee both arrived AND paid. The owner
            // decision is to apply the paid rule EVERYWHERE — earnings total,
            // head-count payout, and tier thresholds — so we filter the arrived
            // set here, BEFORE it feeds any of those calculations. Genuinely
            // unpaid monetary arrivals count nowhere; PACKAGE_CREDIT and free
            // classes remain satisfied (see IsAttendancePaidAsync). The filter
            // is a pure read, so re-runs stay idempotent.
            var arrivedAttendances = new List<Attendance>();
            foreach (var a in rawArrivedAttendances)
            {
                if (await IsAttendancePaidAsync(a)) arrivedAttendances.Add(a);
            }

            // Only count towards tiers if at least one paid attendee arrived.
            // Empty classes (or classes with only unpaid arrivals) must not
            // inflate the tier counter or generate any payout.
            if (arrivedAttendances.Count == 0) continue;

            var isPrivateFmt = session.Capacity == 1 || session.Format == "PRIVATE" || session.Format == "DUO";

            // ── Per-session admin commission override short-circuit ──
            // An admin pinned this session's instructor commission to an exact
            // amount on the class-detail panel, replacing the normal rate/tier
            // computation for this ONE session's instructor. We only reach here
            // once the class actually ran — the `arrivedAttendances.Count == 0`
            // guard above already rejected empty / no-show classes — so the
            // override is never paid for a class nobody attended. Like the imported
            // short-circuit, the amount is folded in AFTER the tier math (see the
            // fold-in below) so PERCENTAGE_TIERED can't overwrite it. Non-negativity
            // is enforced at the API; clamp defensively.
            if (session.CommissionOverride is { } overrideAmount)
            {
                var amount = Math.Max(0m, overrideAmount);
                totalClassesWithAttendees++;
                if (isPrivateFmt) { result.TotalPrivateClasses++; overridePrivateComm += amount; }
                else { result.TotalGroupClasses++; overrideGroupComm += amount; }
                continue;
            }

            // ── Imported historical commission short-circuit ──
            // If any attendee in this session carries a spreadsheet-imported
            // commission, use those amounts verbatim and skip the recompute for
            // this whole session (imported sessions are all-or-nothing).
            // Sum every imported commission on the session — the spreadsheet's
            // amount is authoritative even for rows flagged "doesn't count as a
            // class" (they still carried a recorded commission in the P&L).
            var importedForSession = arrivedAttendances
                .Where(a => a.ImportedCommissionAmount.HasValue)
                .Sum(a => a.ImportedCommissionAmount!.Value);
            if (arrivedAttendances.Any(a => a.ImportedCommissionAmount.HasValue))
            {
                totalClassesWithAttendees++;
                if (isPrivateFmt) { result.TotalPrivateClasses++; importedPrivateComm += importedForSession; }
                else { result.TotalGroupClasses++; importedGroupComm += importedForSession; }
                continue;
            }

            var isPrivate = session.Capacity == 1 || session.Format == "PRIVATE";
            if (!isPrivate)
            {
                result.TotalGroupClasses++;
                totalClassesWithAttendees++;

                if (result.CommissionModelSnapshot == "FIXED_HEADCOUNT")
                {
                    // SPM-90 — the headcount ladder is per SEAT, not per attendance
                    // ROW. A group booking of N seats (att.Quantity == N) counts as
                    // N students, exactly like PERCENTAGE_TIERED sums per-attendee
                    // revenue with quantity. Empty-arrival attendees
                    // (CountsTowardsCommission == false) are excluded from the count.
                    var seatHeadcount = arrivedAttendances
                        .Where(a => a.CountsTowardsCommission)
                        .Sum(a => Math.Max(1, a.Quantity));

                    result.GroupClassEarnings += ResolveHeadcountPayoutFromSnapshot(result, seatHeadcount);
                }
                else if (result.CommissionModelSnapshot == "PERCENTAGE_TIERED")
                {
                    // ── PERCENTAGE_TIERED for group classes ──────────────────
                    // The instructor earns a % of the revenue generated by the
                    // attendees who arrived. Revenue per attendee is determined
                    // from their linked invoice paid balance, falling back to
                    // the session's drop-in price.
                    foreach (var att in arrivedAttendances)
                    {
                        if (!att.CountsTowardsCommission) continue;

                        var revenueBase = await ResolveAttendeeRevenueAsync(att, session);

                        // Apply referral discount.
                        var discountPct = att.ReferralDiscountPct.HasValue
                            ? Math.Clamp(att.ReferralDiscountPct.Value, 0m, 1m)
                            : 0m;
                        var seatRev = revenueBase * (1m - discountPct);
                        // Net any booking-page promo discount (e.g. bring-a-friend free seat).
                        if (att.PromoDiscountAmount is > 0m)
                            seatRev = Math.Max(0m, seatRev - att.PromoDiscountAmount.Value);
                        groupRawRevenue += seatRev;
                    }

                    // Also add flat rate + per-head if configured (hybrid model).
                    result.GroupClassEarnings += result.GroupFlatRatePerClassSnapshot;
                    result.GroupClassEarnings += result.GroupRatePerHeadSnapshot * arrivedAttendances.Count;
                }
                else
                {
                    // Default flat-rate model.
                    result.GroupClassEarnings += result.GroupFlatRatePerClassSnapshot;
                    result.GroupClassEarnings += result.GroupRatePerHeadSnapshot * arrivedAttendances.Count;
                }
            }
            else
            {
                result.TotalPrivateClasses++;
                totalClassesWithAttendees++;

                if (result.CommissionModelSnapshot == "FIXED_HEADCOUNT")
                {
                    var seatHeadcount = arrivedAttendances
                        .Where(a => a.CountsTowardsCommission)
                        .Sum(a => Math.Max(1, a.Quantity));

                    result.PrivateClassEarnings += ResolveHeadcountPayoutFromSnapshot(result, seatHeadcount, isPrivate: true);
                }
                else
                {
                    foreach (var att in arrivedAttendances)
                    {
                        if (!att.CountsTowardsCommission) continue;

                        var revenueBase = await ResolveAttendeeRevenueAsync(att, session);

                        // Apply referral discount.
                        var discountPct = att.ReferralDiscountPct.HasValue
                            ? Math.Clamp(att.ReferralDiscountPct.Value, 0m, 1m)
                            : 0m;
                        var seatRev = revenueBase * (1m - discountPct);
                        if (att.PromoDiscountAmount is > 0m)
                            seatRev = Math.Max(0m, seatRev - att.PromoDiscountAmount.Value);
                        privateRawRevenue += seatRev;
                    }
                }
            }
        }

        // ── Apply tiered commission rates ──────────────────────────────
        // For PERCENTAGE_TIERED, the tier is resolved using the TOTAL class
        // count (group + private) that had at least one arrived attendee.
        // The same rate applies to both group and private raw revenue.
        if (result.CommissionModelSnapshot == "PERCENTAGE_TIERED")
        {
            var totalCountForTier = totalClassesWithAttendees;
            var tieredRate = ResolvePrivateCommissionRateFromSnapshot(result, totalCountForTier);
            result.PrivateClassEarnings = privateRawRevenue * tieredRate;
            result.GroupClassEarnings += groupRawRevenue * tieredRate;
        }
        else if (result.CommissionModelSnapshot != "FIXED_HEADCOUNT")
        {
            // Non-tiered flat model: apply the flat private commission rate to the
            // raw revenue accumulated in the loop.
            //
            // FIXED_HEADCOUNT MUST be excluded here. Its private earnings are already
            // final — computed per-session from the headcount tiers inside the loop
            // (see ResolveHeadcountPayoutFromSnapshot above). This branch would
            // otherwise overwrite that with `privateRawRevenue * privateRate`, and
            // privateRawRevenue is only ever accumulated on the percentage path, so
            // for a headcount instructor it is 0 — zeroing out every private-class
            // commission (the Linna bug).
            var privateRate = ResolvePrivateCommissionRateFromSnapshot(result, result.TotalPrivateClasses);
            result.PrivateClassEarnings = privateRawRevenue * privateRate;
        }

        // Fold in the verbatim spreadsheet-imported commissions AFTER the tier
        // logic (which overwrites PrivateClassEarnings for PERCENTAGE_TIERED).
        result.GroupClassEarnings += importedGroupComm + overrideGroupComm;
        result.PrivateClassEarnings += importedPrivateComm + overridePrivateComm;

        result.TotalPay = result.BaseSalaryAmount + result.GroupClassEarnings + result.PrivateClassEarnings;
        return result;
    }

    /// <inheritdoc />
    public async Task<decimal> CalculateTotalCommissionsAsync(DateTime start, DateTime end)
    {
        // Mirror CalculatePayrollAsync's session scope, but don't persist a run.
        var sessions = await _sessions
            .Find(s => s.StartTime >= start && s.StartTime <= end
                    && s.Status == "COMPLETED"
                    && s.Origin != "BLOCK")
            .ToListAsync();

        decimal total = 0m;
        foreach (var group in sessions.GroupBy(s => s.InstructorId))
        {
            var instructorId = group.Key;
            if (string.IsNullOrEmpty(instructorId)) continue;

            var staff = await _staff.Find(s => s.Id == instructorId).FirstOrDefaultAsync();
            if (staff is null) continue;

            var revision = await _revisions.ResolveAsOfAsync(staff.Id!, end);
            revision = await ApplyCommissionOverrideAsync(staff.Id!, end, revision);

            var result = await AggregateInstructorAsync(staff, revision, group.ToList());
            total += result.GroupClassEarnings + result.PrivateClassEarnings;
        }
        return total;
    }

    /// <summary>
    /// Checks whether a <see cref="MonthlyCommissionOverride"/> exists for the
    /// given staff member in the calendar month containing <paramref name="periodEnd"/>.
    /// If one is found, its fields are merged into a copy of <paramref name="baseRevision"/>
    /// (or a fresh synthetic revision if none exists) so the downstream
    /// <see cref="AggregateInstructorAsync"/> never needs to know the difference.
    /// </summary>
    private async Task<StaffRateRevision?> ApplyCommissionOverrideAsync(
        string staffId, DateTime periodEnd, StaffRateRevision? baseRevision)
    {
        var year = periodEnd.Year;
        var month = periodEnd.Month;

        var ovr = await _commissionOverrides
            .Find(o => o.StaffId == staffId && o.Year == year && o.Month == month)
            .FirstOrDefaultAsync();

        if (ovr is null) return baseRevision;

        // Build a synthetic revision that inherits non-commission fields from
        // the base revision (so BaseSalary, headcount rates, etc. are still
        // version-controlled by the revision ledger) and overrides only the
        // commission-specific fields.
        var merged = baseRevision is not null
            ? new StaffRateRevision
            {
                Id = baseRevision.Id,
                StaffId = baseRevision.StaffId,
                StaffNameSnapshot = baseRevision.StaffNameSnapshot,
                EffectiveFrom = baseRevision.EffectiveFrom,
                ChangeNote = $"[Override applied for {year}-{month:D2}] " + baseRevision.ChangeNote,
                IsBootstrap = baseRevision.IsBootstrap,

                // Commission fields — from the override.
                CommissionModel = ovr.CommissionModel,
                Tiers = ovr.Tiers.Select(t => new CommissionTier
                {
                    MinClasses = t.MinClasses,
                    MaxClasses = t.MaxClasses,
                    CommissionPercentage = t.CommissionPercentage,
                }).ToList(),
                HasTieredPrivateCommission = ovr.HasTieredPrivateCommission,
                FlatPrivateCommissionPct = ovr.FlatPrivateCommissionPct,
                GroupFlatRatePerClass = ovr.GroupFlatRatePerClass,
                GroupRatePerHead = ovr.GroupRatePerHead,
                FreeGroupClassRate = ovr.FreeGroupClassRate,
                FreePrivateClassRate = ovr.FreePrivateClassRate,
                RatePerHead = ovr.RatePerHead,
                HeadcountTiers = ovr.HeadcountTiers.Select(h => new HeadcountPayoutTier
                {
                    MinStudents = h.MinStudents,
                    MaxStudents = h.MaxStudents,
                    RatePerStudent = h.RatePerStudent,
                }).ToList(),
                PrivateRatePerHead = ovr.PrivateRatePerHead,
                PrivateHeadcountTiers = ovr.PrivateHeadcountTiers.Select(h => new HeadcountPayoutTier
                {
                    MinStudents = h.MinStudents,
                    MaxStudents = h.MaxStudents,
                    RatePerStudent = h.RatePerStudent,
                }).ToList(),
                UseMarginalHeadcountTiers = ovr.UseMarginalHeadcountTiers,

                // Non-commission fields — from the base revision.
                BaseSalary = baseRevision.BaseSalary,
                BaseRate = baseRevision.BaseRate,
            }
            : new StaffRateRevision
            {
                StaffId = staffId,
                EffectiveFrom = periodEnd,
                ChangeNote = $"[Synthetic from override for {year}-{month:D2}]",

                CommissionModel = ovr.CommissionModel,
                Tiers = ovr.Tiers.Select(t => new CommissionTier
                {
                    MinClasses = t.MinClasses,
                    MaxClasses = t.MaxClasses,
                    CommissionPercentage = t.CommissionPercentage,
                }).ToList(),
                HasTieredPrivateCommission = ovr.HasTieredPrivateCommission,
                FlatPrivateCommissionPct = ovr.FlatPrivateCommissionPct,
                GroupFlatRatePerClass = ovr.GroupFlatRatePerClass,
                GroupRatePerHead = ovr.GroupRatePerHead,
                FreeGroupClassRate = ovr.FreeGroupClassRate,
                FreePrivateClassRate = ovr.FreePrivateClassRate,
                RatePerHead = ovr.RatePerHead,
                HeadcountTiers = ovr.HeadcountTiers.Select(h => new HeadcountPayoutTier
                {
                    MinStudents = h.MinStudents,
                    MaxStudents = h.MaxStudents,
                    RatePerStudent = h.RatePerStudent,
                }).ToList(),
                PrivateRatePerHead = ovr.PrivateRatePerHead,
                PrivateHeadcountTiers = ovr.PrivateHeadcountTiers.Select(h => new HeadcountPayoutTier
                {
                    MinStudents = h.MinStudents,
                    MaxStudents = h.MaxStudents,
                    RatePerStudent = h.RatePerStudent,
                }).ToList(),
                UseMarginalHeadcountTiers = ovr.UseMarginalHeadcountTiers,
                BaseSalary = ovr.BaseSalary,
                BaseRate = ovr.BaseRate,
            };

        return merged;
    }

    /// <summary>
    /// SPM-113 — money: decides whether an arrived attendee has actually PAID,
    /// and therefore whether they count toward the instructor's commission
    /// (earnings, head-count payout, and tier thresholds alike). Genuinely
    /// unpaid monetary arrivals are excluded everywhere.
    ///
    /// <para>Paid rules (owner decision):</para>
    /// <list type="bullet">
    ///   <item><c>PACKAGE_CREDIT</c> bookings are always paid (the credit was
    ///   purchased up front).</item>
    ///   <item>Free classes (<see cref="Attendance.IsFreeClass"/>) count as
    ///   satisfied — they are deliberately 0₫ revenue, NOT unpaid debt.</item>
    ///   <item>Monetary bookings are paid when a linked <see cref="Invoice"/>
    ///   has <c>Status == "PAID"</c>, OR <see cref="Attendance.AmountPaid"/>
    ///   is &gt; 0, OR <see cref="Attendance.AmountDueAtStudio"/> is null/0
    ///   (nothing left to collect at the studio).</item>
    /// </list>
    ///
    /// <para>The invoice lookup mirrors the one in
    /// <see cref="ResolveAttendeeRevenueAsync"/> so the two surfaces stay
    /// consistent. This is a pure read — re-runs remain idempotent.</para>
    /// </summary>
    private async Task<bool> IsAttendancePaidAsync(Attendance att)
    {
        // Package-credit redemptions were paid for when the package was bought.
        if (att.PaymentMethod == "PACKAGE_CREDIT") return true;

        // Free classes are satisfied (0₫ by design, not an unpaid balance).
        if (att.IsFreeClass) return true;

        // Direct evidence of payment on the attendance row.
        if ((att.AmountPaid ?? 0m) > 0m) return true;

        // Nothing left to collect at the studio ⇒ treated as paid. (null is
        // treated as "no outstanding balance" — matches legacy rows that
        // pre-date the field and the fully-prepaid online flow.)
        if ((att.AmountDueAtStudio ?? 0m) <= 0m) return true;

        // Otherwise, a linked PAID invoice settles it. Mirrors the invoice
        // lookup in ResolveAttendeeRevenueAsync.
        var linkedInvoice = await _invoices.Find(
            Builders<Invoice>.Filter.ElemMatch(
                i => i.Lines,
                Builders<InvoiceLine>.Filter.Eq(l => l.AttendanceId, att.Id)
            )
        ).FirstOrDefaultAsync();

        return linkedInvoice is not null && linkedInvoice.Status == "PAID";
    }

    /// <summary>
    /// Resolves the revenue attributed to a single attendee for commission
    /// calculation. Uses the linked invoice's paid balance as the source of
    /// truth; falls back to the session's snapshotted DropInPrice when no
    /// invoice exists (e.g. package credit or pre-paid bookings).
    /// </summary>
    private async Task<decimal> ResolveAttendeeRevenueAsync(Attendance att, CalendarSession session)
    {
        var qty = Math.Max(1, att.Quantity);

        // ── Package-credit bookings ──────────────────────────────────────
        // When a client redeems a pre-paid package, the invoice shows 0₫ (no new
        // money changed hands), but the instructor's commission must be based on
        // the class's value. Business rule (studio policy): the commission base is
        // the per-class rate WITHIN the package — i.e. what the package sold for
        // divided by its credits — NOT the full drop-in rate. That per-class value
        // is stored on the ClientPackage as FractionalValuePerClass.
        if (att.PaymentMethod == "PACKAGE_CREDIT")
        {
            if (!string.IsNullOrEmpty(att.PackageInstanceId))
            {
                var pkg = await _clientPackages
                    .Find(p => p.Id == att.PackageInstanceId)
                    .FirstOrDefaultAsync();
                if (pkg is not null && pkg.FractionalValuePerClass > 0m)
                {
                    // Duo Private packages break the "credits scale 1:1 with seats"
                    // assumption every other format relies on here: ONE Duo credit
                    // pays for the WHOLE 2-person class (Attendance.Quantity == 2),
                    // unlike a 2-seat group booking or the legacy 2-credit private
                    // duo, where each seat really did cost its own credit. Multiplying
                    // by `qty` for a Duo package would double the revenue base (e.g.
                    // 1,300,000 -> 2,600,000) for any % / PERCENTAGE_TIERED instructor.
                    return string.Equals(pkg.Format, "DUO", StringComparison.OrdinalIgnoreCase)
                        ? pkg.FractionalValuePerClass
                        : pkg.FractionalValuePerClass * qty;
                }
            }
            // Fallback only when the package's per-class value is unknown
            // (e.g. missing package link) — the session's drop-in price.
            return (session.DropInPrice ?? 0m) * qty;
        }

        // ── Monetary-payment bookings ────────────────────────────────────
        // 1. Try to find a linked invoice for this attendance and use its
        //    actual paid amount (TotalNet) as the revenue base.
        var linkedInvoice = await _invoices.Find(
            Builders<Invoice>.Filter.ElemMatch(
                i => i.Lines,
                Builders<InvoiceLine>.Filter.Eq(l => l.AttendanceId, att.Id)
            )
        ).FirstOrDefaultAsync();

        // The "VAT (online only)" surcharge is a pass-through fee, NOT studio
        // revenue, so it must never be part of the commission base. It is stored
        // separately as Invoice.OnlineFeeAmount (never inside a line), so the
        // per-line total below is already fee-free; only the whole-invoice and
        // AmountPaid fallbacks need the fee stripped out. Apportion the fee to
        // this attendee by their share of the invoice's line subtotal.
        decimal onlineFeeShare = 0m;
        if (linkedInvoice is not null && linkedInvoice.OnlineFeeAmount > 0m)
        {
            var lineSubtotal = linkedInvoice.Lines.Sum(l => l.UnitPrice * l.Quantity - l.LineDiscount);
            var myLine = linkedInvoice.Lines.FirstOrDefault(l => l.AttendanceId == att.Id);
            var myLineTotal = myLine is not null ? (myLine.UnitPrice * myLine.Quantity - myLine.LineDiscount) : 0m;
            onlineFeeShare = (lineSubtotal > 0m && myLineTotal > 0m)
                ? linkedInvoice.OnlineFeeAmount * (myLineTotal / lineSubtotal)
                : linkedInvoice.OnlineFeeAmount; // single-booking invoice: exclude the whole fee
        }

        if (linkedInvoice is not null && linkedInvoice.Status == "PAID")
        {
            // Prefer the specific line total (already excludes the online fee).
            // Note: invoice line already includes quantity in its total.
            var line = linkedInvoice.Lines
                .FirstOrDefault(l => l.AttendanceId == att.Id);
            if (line is not null)
            {
                var lineTotal = line.UnitPrice * line.Quantity - line.LineDiscount;
                if (lineTotal > 0m) return lineTotal;
            }
            // Whole-invoice fallback: strip the online fee out of the net.
            var netExFee = linkedInvoice.TotalNet - linkedInvoice.OnlineFeeAmount;
            if (netExFee > 0m) return netExFee;
        }

        // 2. If the attendance has a recorded paid amount, use that — less this
        //    attendee's share of any online fee that was bundled into the payment.
        if ((att.AmountPaid ?? 0m) > 0m)
        {
            return Math.Max(0m, (att.AmountPaid ?? 0m) - onlineFeeShare);
        }

        // 3. No monetary payment recorded (e.g. booked "pay at studio" but the
        //    client is a package member). Business rule: if the client holds an
        //    active package for THIS class format, the class draws from that
        //    package — commission on the package's per-class rate, NOT the full
        //    drop-in. Only genuine full-price drop-in payments (captured in steps
        //    1–2 above) commission on the drop-in rate.
        if (!string.IsNullOrEmpty(session.Format))
        {
            var memberPkg = await _clientPackages
                .Find(p => p.ClientId == att.ClientId
                           && p.Format == session.Format
                           && p.FractionalValuePerClass > 0m
                           && (p.Status == "ACTIVE" || p.Status == "LOW_BALANCE"))
                .FirstOrDefaultAsync();
            if (memberPkg is not null)
                return memberPkg.FractionalValuePerClass * qty;
        }

        // 4. Fallback: session's snapshotted drop-in price × quantity.
        return (session.DropInPrice ?? 0m) * qty;
    }

    /// <summary>
    /// Looks up the commission rate that applies to the given private-class count
    /// for this staff member, reading from the live <see cref="Staff"/> document.
    ///
    /// <para>
    /// Preserved for backward compatibility with the test suite + the instructor
    /// self-service portal's tier-progress meter (which reads the LIVE rate
    /// sheet to compute "X more classes until your next tier" — that's a
    /// forecast, not a historical fact, so the live sheet is correct here).
    /// </para>
    ///
    /// <para>
    /// The payroll calculation itself goes through
    /// <see cref="ResolvePrivateCommissionRateFromSnapshot"/> instead, so it
    /// is unaffected by future edits to <c>Staff</c>.
    /// </para>
    /// </summary>
    public static decimal ResolvePrivateCommissionRate(Staff staff, int privateClassCount)
    {
        if (!staff.HasTieredPrivateCommission || staff.Tiers.Count == 0)
        {
            return NormalizeCommissionPct(staff.FlatPrivateCommissionPct);
        }
        var matching = staff.Tiers
            .Where(t => privateClassCount >= t.MinClasses
                     && (!t.MaxClasses.HasValue || privateClassCount <= t.MaxClasses.Value))
            .OrderByDescending(t => t.CommissionPercentage)
            .FirstOrDefault();
        return NormalizeCommissionPct(matching?.CommissionPercentage ?? staff.FlatPrivateCommissionPct);
    }

    /// <summary>
    /// Snapshot-driven counterpart of <see cref="ResolvePrivateCommissionRate"/>.
    /// Reads only from the <see cref="InstructorPayrollResult"/> snapshot block
    /// so historical re-runs are guaranteed to reproduce the original rate even
    /// after the live <see cref="Staff"/> document has been edited.
    /// </summary>
    private static decimal ResolvePrivateCommissionRateFromSnapshot(InstructorPayrollResult r, int privateClassCount)
    {
        if (!r.HasTieredPrivateCommissionSnapshot || r.TiersSnapshot.Count == 0)
        {
            return NormalizeCommissionPct(r.FlatPrivateCommissionPctSnapshot);
        }
        var matching = r.TiersSnapshot
            .Where(t => privateClassCount >= t.MinClasses
                     && (!t.MaxClasses.HasValue || privateClassCount <= t.MaxClasses.Value))
            .OrderByDescending(t => t.CommissionPercentage)
            .FirstOrDefault();
        return NormalizeCommissionPct(matching?.CommissionPercentage ?? r.FlatPrivateCommissionPctSnapshot);
    }

    /// <summary>
    /// Self-healing normalizer for commission percentage values.
    /// The DB contract is that rates are stored as decimal fractions (0.20 = 20%).
    /// Legacy bad saves wrote whole numbers (20.0 instead of 0.20).
    /// Any value greater than 1.0 is assumed to be whole-number percent and is
    /// divided by 100; values already in [0, 1] are returned unchanged.
    /// This matches the identical logic on the frontend (toDisplayPct / toStorePct).
    /// </summary>
    private static decimal NormalizeCommissionPct(decimal raw)
        => raw > 1m ? raw / 100m : raw;

    /// <summary>
    /// Resolves the matching rung's percentage for a revenue-tiered commission
    /// ladder (shared by the revenue-split and marketing commission passes).
    /// </summary>
    private static decimal ResolveRevenueTierPct(List<RevenueCommissionTier> tiers, decimal monthlyRevenue)
    {
        var rung = tiers
            .Where(t => monthlyRevenue >= t.MinRevenue
                     && (t.MaxRevenue == null || monthlyRevenue < t.MaxRevenue.Value))
            .OrderByDescending(t => t.MinRevenue)
            .FirstOrDefault()
            ?? tiers.OrderByDescending(t => t.MinRevenue).First();
        return NormalizeCommissionPct(rung.Percentage);
    }

    /// <summary>
    /// Computes payout for a single group class on the <c>FIXED_HEADCOUNT</c> model.
    /// Preserved for backward compatibility with the existing test suite which
    /// asserts on live <see cref="Staff"/> input.
    /// </summary>
    public static decimal ResolveHeadcountPayout(Staff staff, int students)
        => ResolveHeadcountPayout(staff, students, isPrivate: false);

    /// <summary>
    /// Computes payout for a single class on the <c>FIXED_HEADCOUNT</c> model,
    /// selecting either the group/shared ladder or the private-class ladder.
    /// </summary>
    public static decimal ResolveHeadcountPayout(Staff staff, int students, bool isPrivate)
    {
        if (students <= 0) return 0m;

        var tiers = isPrivate && staff.PrivateHeadcountTiers is { Count: > 0 }
            ? staff.PrivateHeadcountTiers
            : staff.HeadcountTiers;

        var fallbackRate = isPrivate && staff.PrivateRatePerHead > 0m
            ? staff.PrivateRatePerHead
            : staff.RatePerHead;

        return ResolveHeadcountPayoutCore(tiers, fallbackRate, staff.UseMarginalHeadcountTiers, students);
    }

    /// <summary>
    /// Snapshot-driven counterpart of <see cref="ResolveHeadcountPayout"/>. Reads
    /// only from the <see cref="InstructorPayrollResult"/> snapshot so historical
    /// re-runs reproduce the original ladder even after the live <c>Staff</c>
    /// document is edited.
    /// </summary>
    private static decimal ResolveHeadcountPayoutFromSnapshot(InstructorPayrollResult r, int students, bool isPrivate = false)
    {
        if (students <= 0) return 0m;

        var tiers = isPrivate && r.PrivateHeadcountTiersSnapshot is { Count: > 0 }
            ? r.PrivateHeadcountTiersSnapshot
            : r.HeadcountTiersSnapshot;

        var fallbackRate = isPrivate && r.PrivateRatePerHeadSnapshot > 0m
            ? r.PrivateRatePerHeadSnapshot
            : r.RatePerHeadSnapshot;

        return ResolveHeadcountPayoutCore(tiers, fallbackRate, r.UseMarginalHeadcountTiersSnapshot, students);
    }

    private static decimal ResolveHeadcountPayoutCore(
        IReadOnlyList<HeadcountPayoutTier>? tiers,
        decimal fallbackRate,
        bool useMarginal,
        int students)
    {
        if (tiers is null || tiers.Count == 0)
        {
            return fallbackRate * students;
        }

        var ordered = tiers.OrderBy(t => t.MinStudents).ToList();

        if (useMarginal)
        {
            decimal total = 0m;
            for (int n = 1; n <= students; n++)
            {
                var rung = ordered.FirstOrDefault(t =>
                    n >= t.MinStudents && (!t.MaxStudents.HasValue || n <= t.MaxStudents.Value));
                rung ??= ordered.First();
                total += rung.RatePerStudent;
            }
            return total;
        }

        var flatRung = ordered.FirstOrDefault(t =>
            students >= t.MinStudents && (!t.MaxStudents.HasValue || students <= t.MaxStudents.Value));
        flatRung ??= students > ordered.Last().MinStudents ? ordered.Last() : ordered.First();
        return flatRung.RatePerStudent * students;
    }
}
