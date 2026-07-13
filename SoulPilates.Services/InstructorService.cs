using MongoDB.Driver;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

/// <summary>
/// P3-S09 + P3-S10 — backing service for the instructor self-service portal.
///
/// <para>
/// Three operations:
/// <list type="bullet">
///   <item><b>GetProfileAsync</b> — redacted profile read (P3-S09).</item>
///   <item><b>GetUpcomingScheduleAsync</b> — next 30 days of classes (P3-S10).</item>
///   <item><b>GetCurrentMonthEarningsAsync</b> — live-recalc current-month earnings with tier-progress meter (P3-S10).</item>
/// </list>
/// </para>
/// </summary>
public class InstructorService : IInstructorService
{
    private readonly IMongoCollection<Staff> _staff;
    private readonly IMongoCollection<CalendarSession> _sessions;
    private readonly IMongoCollection<Attendance> _attendances;
    private readonly IMongoCollection<Expense> _expenses;
    private readonly IPayrollService _payroll;

    public InstructorService(MongoDbContext dbContext, IPayrollService payroll)
    {
        _staff = dbContext.GetCollection<Staff>("Staff");
        _sessions = dbContext.GetCollection<CalendarSession>("CalendarSessions");
        _attendances = dbContext.GetCollection<Attendance>("Attendances");
        _expenses = dbContext.GetCollection<Expense>("Expenses");
        _payroll = payroll;
    }

    public async Task<InstructorProfileDto?> GetProfileAsync(string? staffId)
    {
        // Two null-cases collapse to a single 404 in the controller:
        // 1. The user has no StaffId at all (the startup linker
        //    couldn't resolve them, or they're Admin/Owner).
        // 2. The user has a StaffId but the referenced Staff row was
        //    deleted (data drift between the User and Staff
        //    collections, possible after an admin staff-delete).
        if (string.IsNullOrWhiteSpace(staffId)) return null;

        var staff = await _staff.Find(s => s.Id == staffId).FirstOrDefaultAsync();
        if (staff == null) return null;

        // Explicit field-by-field projection — locks the redaction
        // surface so a future Staff schema expansion (e.g. a new
        // financial field) can't accidentally leak via reflection
        // or a serializer behaviour change.
        return new InstructorProfileDto
        {
            StaffId = staff.Id!,
            Name = staff.Name,
            Role = staff.Role,
            Email = staff.Email,
            Phone = staff.Phone,
        };
    }

    // ─── P3-S10 — Schedule ──────────────────────────────────────────

    public async Task<List<InstructorScheduleEntryDto>> GetUpcomingScheduleAsync(string? staffId)
    {
        // Missing-id contract: return empty rather than null so the
        // controller can blanket-treat the response as a list without
        // distinguishing "no link" from "no upcoming classes". The
        // unlinked case is already trapped by the /me endpoint and
        // its banner.
        if (string.IsNullOrWhiteSpace(staffId)) return new();

        var now = DateTime.UtcNow;
        var horizon = now.AddDays(30);

        var sessions = await _sessions
            .Find(s => s.InstructorId == staffId
                    && s.StartTime >= now
                    && s.StartTime <= horizon
                    && (s.Status == "SCHEDULED" || s.Status == "COMPLETED"))
            .SortBy(s => s.StartTime)
            .ToListAsync();

        if (sessions.Count == 0) return new();

        // One round-trip for the entire roster set — much cheaper than
        // a Find-per-session loop for a long upcoming list.
        var sessionIds = sessions.Select(s => s.Id!).ToList();
        var attendances = await _attendances
            .Find(a => sessionIds.Contains(a.CalendarSessionId!))
            .ToListAsync();
        var bySession = attendances
            .GroupBy(a => a.CalendarSessionId!)
            .ToDictionary(g => g.Key, g => g.ToList());

        return sessions.Select(session => new InstructorScheduleEntryDto
        {
            SessionId = session.Id!,
            StartTime = session.StartTime,
            EndTime = session.EndTime,
            ClassName = session.ClassName,
            Format = session.Format,
            Status = session.Status,
            Capacity = session.Capacity,
            CurrentBookings = session.CurrentBookings,
            Roster = bySession.TryGetValue(session.Id!, out var atts)
                ? atts
                    .Where(a => a.Status != "CANCELLED")
                    .Select(a => new InstructorScheduleRosterEntryDto
                    {
                        // Q3-S10-6 default (A): full client name only.
                        // Phone / email / payment data deliberately omitted.
                        ClientName = a.ClientName ?? "Guest",
                        Status = a.Status,
                        IsFreeClass = a.IsFreeClass,
                        Goals = a.Goals,
                    })
                    .ToList()
                : new(),
        }).ToList();
    }

    /// <summary>
    /// Counts of the instructor's actual classes (excludes blocked/cancelled) for
    /// today, this week (Mon-start) and this month — all in studio-local time
    /// (Asia/Ho_Chi_Minh, UTC+7), since sessions are stored in UTC.
    /// </summary>
    public async Task<Dictionary<int, int>> GetClassDaysAsync(string? staffId, int? year, int? month)
    {
        var result = new Dictionary<int, int>();
        if (string.IsNullOrWhiteSpace(staffId)) return result;

        var tz = TimeSpan.FromHours(7); // Asia/Ho_Chi_Minh, no DST
        var nowLocal = DateTime.UtcNow + tz;
        var y = year ?? nowLocal.Year;
        var mo = month ?? nowLocal.Month;
        var monthLocal = new DateTime(y, mo, 1);

        // A class only counts once it's actually been taught: COMPLETED with at
        // least one attendee who checked in (mirrors the commission class-count rule).
        // NOTE: these boundaries MUST be stamped Kind=Utc. Without it they are
        // Kind=Unspecified, and the Mongo driver serializes them via ToUniversalTime()
        // which — on a host running in Asia/Ho_Chi_Minh (UTC+7) — shifts the window 7h
        // earlier, pulling the previous month's late-evening classes in (they then
        // bucket to day 30/31 → a phantom "class taught" on a future date).
        var monthStartUtc = DateTime.SpecifyKind(monthLocal - tz, DateTimeKind.Utc);
        var monthEndUtc = DateTime.SpecifyKind(monthLocal.AddMonths(1) - tz, DateTimeKind.Utc);
        var completed = await _sessions.Find(Builders<CalendarSession>.Filter.And(
                Builders<CalendarSession>.Filter.Eq(s => s.InstructorId, staffId),
                Builders<CalendarSession>.Filter.Eq(s => s.Status, "COMPLETED"),
                Builders<CalendarSession>.Filter.Gte(s => s.StartTime, monthStartUtc),
                Builders<CalendarSession>.Filter.Lt(s => s.StartTime, monthEndUtc)))
            .Project(s => new { s.Id, s.StartTime })
            .ToListAsync();
        if (completed.Count == 0) return result;

        var ids = completed.Select(c => c.Id).ToList();
        var arrivedCursor = await _attendances.DistinctAsync(a => a.CalendarSessionId,
            Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.In(a => a.CalendarSessionId, ids),
                Builders<Attendance>.Filter.In(a => a.Status, new[] { "CHECKED_IN", "ARRIVED" })));
        var arrivedSet = (await arrivedCursor.ToListAsync())
            .Where(x => !string.IsNullOrEmpty(x)).ToHashSet();

        // Bucket each taught class by its studio-local day-of-month.
        foreach (var c in completed)
        {
            if (!arrivedSet.Contains(c.Id)) continue;
            var localDay = (c.StartTime + tz).Day;
            result[localDay] = result.GetValueOrDefault(localDay) + 1;
        }
        return result;
    }

    // ─── P3-S10 — Earnings ──────────────────────────────────────────

    public async Task<InstructorEarningsDto?> GetCurrentMonthEarningsAsync(
        string? staffId, int? year = null, int? month = null)
    {
        if (string.IsNullOrWhiteSpace(staffId)) return null;

        // Confirm the staff row still exists before delegating — keeps
        // the not-found mapping uniform across all three /api/instructor
        // endpoints (profile, schedule's empty-list, earnings's null).
        var staff = await _staff.Find(s => s.Id == staffId).FirstOrDefaultAsync();
        if (staff is null) return null;

        // First-of-month → last-millisecond-of-month. Using UTC to
        // match how CalendarSession.StartTime is stored. Defaults to the
        // current month; an explicit year+month lets instructors review any
        // prior month's earnings.
        var now = DateTime.UtcNow;
        var y = (year is >= 2000 and <= 3000) ? year.Value : now.Year;
        var m = (month is >= 1 and <= 12) ? month.Value : now.Month;
        var periodStart = new DateTime(y, m, 1, 0, 0, 0, DateTimeKind.Utc);
        var periodEnd = periodStart.AddMonths(1).AddTicks(-1);

        var result = await _payroll.CalculateForInstructorAsync(staffId, periodStart, periodEnd);
        if (result is null) return null; // Defensive — service already validated staff.

        // For PERCENTAGE_TIERED the tier is resolved using the TOTAL
        // class count (group + private), matching AggregateInstructorAsync.
        // For other models, only private classes drive the tier ladder.
        var classesForTier = (result.CommissionModelSnapshot == "PERCENTAGE_TIERED")
            ? result.TotalGroupClasses + result.TotalPrivateClasses
            : result.TotalPrivateClasses;

        // Base salary now lives on the Expenses "Salaries" tab (salary-tagged
        // expense per staff+month), not on Staff.BaseSalary. Pull this month's
        // salary so it surfaces on the instructor's earnings page and total.
        var monthlySalary = (await _expenses
                .Find(e => e.SalaryForStaffId == staffId
                        && e.DateIncurred >= periodStart && e.DateIncurred <= periodEnd)
                .ToListAsync())
            .Sum(e => e.Amount);

        return new InstructorEarningsDto
        {
            PeriodStart = periodStart,
            PeriodEnd = periodEnd,
            BaseSalaryAmount = monthlySalary,
            GroupClassEarnings = result.GroupClassEarnings,
            PrivateClassEarnings = result.PrivateClassEarnings,
            TotalPay = result.TotalPay - result.BaseSalaryAmount + monthlySalary,
            TotalGroupClasses = result.TotalGroupClasses,
            TotalPrivateClasses = result.TotalPrivateClasses,
            TierProgress = ComputeTierProgress(staff, classesForTier),
            HeadcountBreakdown = await ComputeHeadcountBreakdownAsync(
                staffId, periodStart, periodEnd, result),
        };
    }

    /// <summary>
    /// SPM-90 — builds the headcount-payout breakdown for the earnings page.
    /// Only fixed-headcount instructors get a non-null result; every other
    /// commission model returns null so the frontend hides the block.
    ///
    /// <para>
    /// Counts students the same way <see cref="PayrollService.AggregateInstructorAsync"/>
    /// does: each booked SEAT is a student (sum <c>Attendance.Quantity</c>),
    /// only arrived attendances (<c>CHECKED_IN</c>/<c>ARRIVED</c>) of completed
    /// group classes are considered, and empty-arrival attendees
    /// (<c>CountsTowardsCommission == false</c>) are excluded. The resolved
    /// payout itself is read straight from <paramref name="result"/> — for the
    /// fixed-headcount model the ladder is the only contributor to
    /// <c>GroupClassEarnings</c> — so this method never re-derives the money,
    /// it only derives the student count for display.
    /// </para>
    /// </summary>
    private async Task<HeadcountBreakdownDto?> ComputeHeadcountBreakdownAsync(
        string staffId, DateTime periodStart, DateTime periodEnd, InstructorPayrollResult result)
    {
        if (result.CommissionModelSnapshot != "FIXED_HEADCOUNT") return null;

        // Mirror the payroll path's session filter exactly: this instructor's
        // COMPLETED, non-BLOCK sessions in the window.
        var sessions = await _sessions
            .Find(s => s.InstructorId == staffId
                    && s.StartTime >= periodStart
                    && s.StartTime <= periodEnd
                    && s.Status == "COMPLETED"
                    && s.Origin != "BLOCK")
            .ToListAsync();

        var totalStudents = 0;
        var groupClasses = 0;
        foreach (var session in sessions)
        {
            var isPrivate = session.Capacity == 1 || session.Format == "PRIVATE";
            if (isPrivate) continue; // headcount payout is group-class only

            var arrived = await _attendances
                .Find(a => a.CalendarSessionId == session.Id
                        && (a.Status == "CHECKED_IN" || a.Status == "ARRIVED")
                        && a.Status != "CANCELLED")
                .ToListAsync();

            // An empty class never counts toward tiers in the payroll path.
            if (arrived.Count == 0) continue;
            groupClasses++;

            // Each booked SEAT is a student; exclude empty-arrival attendees.
            totalStudents += arrived
                .Where(a => a.CountsTowardsCommission)
                .Sum(a => Math.Max(1, a.Quantity));
        }

        // The fixed-headcount model adds nothing to group earnings except the
        // resolved ladder payout, so GroupClassEarnings IS the headcount payout.
        var payout = result.GroupClassEarnings;
        var hasLadder = result.HeadcountTiersSnapshot.Count > 0;

        return new HeadcountBreakdownDto
        {
            TotalStudentsCounted = totalStudents,
            TotalGroupClasses = groupClasses,
            HeadcountPayout = payout,
            AveragePerStudent = totalStudents > 0 ? payout / totalStudents : 0m,
            HasLadder = hasLadder,
            UseMarginalTiers = hasLadder && result.UseMarginalHeadcountTiersSnapshot,
        };
    }

    /// <summary>
    /// P3-S10 — derives the tier-progress meter sub-object from the
    /// instructor's current private-class count.
    ///
    /// <para>
    /// Null return = "flat commission" (frontend hides the meter).
    /// Non-null with NextTierRate == null = "at the top rung"
    /// (frontend hides the "X more to next tier" hint but still
    /// shows the current rate).
    /// </para>
    /// </summary>
    private static TierProgressDto? ComputeTierProgress(Staff staff, int classesCompleted)
    {
        // SPM-114 — the tier ladder only applies to the PERCENTAGE_TIERED model.
        // Fixed-headcount / fixed-salary / revenue-split instructors must never
        // surface the tier-progress meter, so bail out before any tier lookup.
        if (staff.CommissionModel != "PERCENTAGE_TIERED")
        {
            return null;
        }

        if (!staff.HasTieredPrivateCommission || staff.Tiers.Count == 0)
        {
            // Flat-commission instructor — no meter.
            return null;
        }

        var currentRate = PayrollService.ResolvePrivateCommissionRate(staff, classesCompleted);

        // Find the *next* rung above the current count. The Tiers
        // collection is free-form, so sort by MinClasses just in case
        // the admin UX inserted them out of order.
        var nextTier = staff.Tiers
            .OrderBy(t => t.MinClasses)
            .FirstOrDefault(t => t.MinClasses > classesCompleted);

        return new TierProgressDto
        {
            CurrentRate = currentRate,
            ClassesAtCurrentTier = classesCompleted,
            ClassesToNextTier = nextTier is not null
                ? nextTier.MinClasses - classesCompleted
                : null,
            NextTierRate = nextTier?.CommissionPercentage,
        };
    }
}
