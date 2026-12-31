using MongoDB.Driver;
using SoulPilates.Modules.Scheduling.Contracts;

namespace SoulPilates.Modules.Scheduling.Application;

internal sealed class SchedulingImport(IMongoDatabase db) : ISchedulingImport
{
    private readonly IMongoCollection<Attendance> _attendances = db.GetCollection<Attendance>("Attendances");
    private readonly IMongoCollection<CalendarSession> _calendarSessions = db.GetCollection<CalendarSession>("CalendarSessions");
    private readonly IMongoCollection<ClassBlueprint> _classBlueprints = db.GetCollection<ClassBlueprint>("ClassBlueprints");

    public Task InsertAttendanceAsync(Attendance item, CancellationToken ct) =>
        _attendances.InsertOneAsync(item, cancellationToken: ct);

    public Task InsertCalendarSessionAsync(CalendarSession item, CancellationToken ct) =>
        _calendarSessions.InsertOneAsync(item, cancellationToken: ct);

    public Task InsertClassBlueprintAsync(ClassBlueprint item, CancellationToken ct) =>
        _classBlueprints.InsertOneAsync(item, cancellationToken: ct);

    public Task ReplaceClassBlueprintAsync(ClassBlueprint item, CancellationToken ct) =>
        _classBlueprints.ReplaceOneAsync(x => x.Id == item.Id, item, cancellationToken: ct);

    public Task<List<ClassBlueprint>> ListBlueprintsAsync(CancellationToken ct) =>
        _classBlueprints.Find(_ => true).ToListAsync(ct);

    public Task<ClassBlueprint?> BlueprintForFormatAsync(string format, CancellationToken ct) =>
        _classBlueprints.Find(b => b.Format == format).FirstOrDefaultAsync(ct)!;

    public Task<bool> HasBlueprintAsync(string name, string? format, CancellationToken ct) =>
        _classBlueprints.Find(b => b.ClassName == name && (format == null || b.Format == format)).AnyAsync(ct);

    public Task<List<Attendance>> UnlinkedAttendancesAsync(CancellationToken ct) =>
        _attendances.Find(a => a.CalendarSessionId == null).ToListAsync(ct);

    public Task<Attendance?> FindBookingAsync(string clientId, DateTime start, DateTime end, CancellationToken ct) =>
        _attendances.Find(a => a.ClientId == clientId && a.BookedAt >= start && a.BookedAt < end && a.Status != "CANCELLED").FirstOrDefaultAsync(ct)!;

    public Task<List<Attendance>> CheckedInAsync(string sessionId, CancellationToken ct) =>
        _attendances.Find(a => a.CalendarSessionId == sessionId && a.Status == "CHECKED_IN").ToListAsync(ct);

    public Task<List<CalendarSession>> CompletedAsync(DateTime start, DateTime end, CancellationToken ct) =>
        _calendarSessions.Find(s => s.StartTime >= start && s.StartTime <= end && s.Status == "COMPLETED").ToListAsync(ct);

    public Task<List<CalendarSession>> SessionsForDayAsync(DateTime start, DateTime end, CancellationToken ct) =>
        _calendarSessions.Find(s => s.StartTime >= start && s.StartTime < end).SortBy(s => s.StartTime).ToListAsync(ct);

    public Task<long> CountAttendancesAsync(string sessionId, CancellationToken ct) =>
        _attendances.CountDocumentsAsync(a => a.CalendarSessionId == sessionId, cancellationToken: ct);

    public Task LinkAttendancesAsync(List<string?> ids, string sessionId, CancellationToken ct) =>
        _attendances.UpdateManyAsync(a => ids.Contains(a.Id),
            Builders<Attendance>.Update.Set(a => a.CalendarSessionId, sessionId), cancellationToken: ct);

    public Task EnrichBookingAsync(Attendance existing, string reference, string? email, string? phone, bool online, CancellationToken ct)
    {
        var update = Builders<Attendance>.Update
            .Set(a => a.BookingReference, string.IsNullOrWhiteSpace(existing.BookingReference) ? reference : existing.BookingReference)
            .Set(a => a.ClientEmail, string.IsNullOrWhiteSpace(existing.ClientEmail) ? email : existing.ClientEmail)
            .Set(a => a.ClientPhone, string.IsNullOrWhiteSpace(existing.ClientPhone) ? phone : existing.ClientPhone);
        if (online && existing.BookingSource == "ADMIN") update = update.Set(a => a.BookingSource, "ONLINE");
        return _attendances.UpdateOneAsync(a => a.Id == existing.Id, update, cancellationToken: ct);
    }

    public Task<long> CountSessionsAsync(string id, CancellationToken ct) =>
        _calendarSessions.CountDocumentsAsync(x => x.InstructorId == id, cancellationToken: ct);

    public Task ReassignSessionsAsync(string oldId, string newId, CancellationToken ct) =>
        _calendarSessions.UpdateManyAsync(x => x.InstructorId == oldId,
            Builders<CalendarSession>.Update.Set(x => x.InstructorId, newId), cancellationToken: ct);

    public Task<long> CountFreelanceSessionsAsync(string id, CancellationToken ct) =>
        _calendarSessions.CountDocumentsAsync(x => x.FreelanceStaffId == id, cancellationToken: ct);

    public Task ReassignFreelanceSessionsAsync(string oldId, string newId, CancellationToken ct) =>
        _calendarSessions.UpdateManyAsync(x => x.FreelanceStaffId == oldId,
            Builders<CalendarSession>.Update.Set(x => x.FreelanceStaffId, newId), cancellationToken: ct);

    public Task<long> CountBlueprintsAsync(string id, CancellationToken ct) =>
        _classBlueprints.CountDocumentsAsync(x => x.DefaultInstructorId == id, cancellationToken: ct);

    public Task ReassignBlueprintsAsync(string oldId, string newId, string name, CancellationToken ct) =>
        _classBlueprints.UpdateManyAsync(x => x.DefaultInstructorId == oldId,
            Builders<ClassBlueprint>.Update.Set(x => x.DefaultInstructorId, newId).Set(x => x.DefaultInstructorName, name), cancellationToken: ct);
}
