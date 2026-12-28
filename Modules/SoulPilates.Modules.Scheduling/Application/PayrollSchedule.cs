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
}
