using MongoDB.Driver;
using SoulPilates.Modules.Scheduling.Contracts;

namespace SoulPilates.Modules.Scheduling.Application;

internal sealed class InstructorSchedule(IMongoDatabase db) : IInstructorSchedule
{
    private readonly IMongoCollection<CalendarSession> _sessions = db.GetCollection<CalendarSession>("CalendarSessions");
    private readonly IMongoCollection<Attendance> _attendances = db.GetCollection<Attendance>("Attendances");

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

    public async Task<(int Students, int Classes)> GetGroupHeadcountAsync(
        string staffId, DateTime periodStart, DateTime periodEnd)
    {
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

        return (totalStudents, groupClasses);
    }
}
