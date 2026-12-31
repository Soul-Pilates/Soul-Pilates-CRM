using MongoDB.Driver;
using SoulPilates.Modules.Scheduling.Contracts;

namespace SoulPilates.Modules.Scheduling.Application;

internal sealed class PayrollSchedule(IMongoDatabase db) : IPayrollSchedule
{
    private readonly IMongoCollection<CalendarSession> _sessions = db.GetCollection<CalendarSession>("CalendarSessions");
    private readonly IMongoCollection<Attendance> _attendances = db.GetCollection<Attendance>("Attendances");

    public Task<List<CalendarSession>> CompletedAsync(DateTime start, DateTime end, string? instructorId = null) =>
        _sessions.Find(s => s.StartTime >= start && s.StartTime <= end && s.Status == "COMPLETED"
            && s.Origin != "BLOCK" && (instructorId == null || s.InstructorId == instructorId)).ToListAsync();

    public Task<List<Attendance>> ArrivalsAsync(string? sessionId) =>
        _attendances.Find(a => a.CalendarSessionId == sessionId &&
            (a.Status == "CHECKED_IN" || a.Status == "ARRIVED")).ToListAsync();

    public Task<List<ReceptionistSession>> StudioSessionsAsync(DateTime start, DateTime nextMonth, CancellationToken ct) =>
        _sessions.Find(s => s.Status == "COMPLETED" && s.StartTime >= start && s.StartTime < nextMonth && !s.IsFreelance)
            .Project(s => new ReceptionistSession(s.Id!, s.StartTime)).ToListAsync(ct);

    public Task<List<Attendance>> StudioArrivalsAsync(List<string> sessionIds, CancellationToken ct) =>
        _attendances.Find(Builders<Attendance>.Filter.And(
            Builders<Attendance>.Filter.In(a => a.CalendarSessionId, sessionIds),
            Builders<Attendance>.Filter.In(a => a.Status, new[] { "CHECKED_IN", "ARRIVED" }))).ToListAsync(ct);

    private static readonly string[] CountingAttendanceStatuses = { "CHECKED_IN", "ARRIVED" };

    // Classes taught is never admin-entered — it mirrors PayrollService's own
    // instructor session scope exactly (CompletedSessions in the month) so
    // this always matches what payroll/the instructor portal already count.
    public async Task<int> ComputeClassesTaughtAsync(string staffId, int year, int month, CancellationToken ct)
    {
        var start = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddMonths(1).AddTicks(-1);
        return (int)await _sessions.CountDocumentsAsync(
            s => s.InstructorId == staffId
                && s.StartTime >= start && s.StartTime <= end
                && s.Status == "COMPLETED"
                && s.Origin != "BLOCK",
            cancellationToken: ct);
    }

    // Studio-wide (not per-receptionist) — there is no data linking a specific
    // checked-in attendee or package sale to the receptionist who handled it,
    // so every reception staff member sees the same real number for the month,
    // exactly like the legacy ReceptionistKpiService's revenue/package tiers.
    public async Task<int> ComputeHeadcountAsync(int year, int month, CancellationToken ct)
    {
        var start = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddMonths(1);
        var sessionIds = await _sessions
            .Find(s => s.StartTime >= start && s.StartTime < end && s.Status == "COMPLETED")
            .Project(s => s.Id)
            .ToListAsync(ct);
        if (sessionIds.Count == 0) return 0;

        var clientIds = await _attendances
            .Find(Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.In(a => a.CalendarSessionId, sessionIds),
                Builders<Attendance>.Filter.In(a => a.Status, CountingAttendanceStatuses)))
            .Project(a => a.ClientId)
            .ToListAsync(ct);
        return clientIds.Distinct().Count();
    }
}
