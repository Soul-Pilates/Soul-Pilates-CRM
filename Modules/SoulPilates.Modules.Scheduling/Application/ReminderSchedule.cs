using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Modules.Scheduling.Contracts;

namespace SoulPilates.Modules.Scheduling.Application;

internal sealed class ReminderSchedule(IMongoDatabase db) : IReminderSchedule
{
    private readonly IMongoCollection<Attendance> _attendances = db.GetCollection<Attendance>("Attendances");
    private readonly IMongoCollection<CalendarSession> _sessions = db.GetCollection<CalendarSession>("CalendarSessions");

    public Task<List<CalendarSession>> StartingAsync(DateTime windowStart, DateTime windowEnd, CancellationToken ct)
    {
        var sessionFilter = Builders<CalendarSession>.Filter.And(
            Builders<CalendarSession>.Filter.Eq(s => s.Status, "SCHEDULED"),
            Builders<CalendarSession>.Filter.Gte(s => s.StartTime, windowStart),
            Builders<CalendarSession>.Filter.Lt(s => s.StartTime, windowEnd));

        return _sessions.Find(sessionFilter).ToListAsync(ct);
    }

    public Task<List<Attendance>> ForReminderAsync(List<string> sessionIds, string windowTag, CancellationToken ct)
    {
        var attendanceFilter = Builders<Attendance>.Filter.And(
            Builders<Attendance>.Filter.In(a => a.CalendarSessionId, sessionIds),
            Builders<Attendance>.Filter.In(a => a.Status, new[] { "BOOKED", "CHECKED_IN" }),
            Builders<Attendance>.Filter.Ne(a => a.ClientEmail, null),
            Builders<Attendance>.Filter.Not(Builders<Attendance>.Filter.AnyEq(a => a.RemindersSent, windowTag)));

        return _attendances.Find(attendanceFilter).ToListAsync(ct);
    }

    public Task<List<CalendarSession>> EndingAsync(DateTime windowStart, DateTime windowEnd, CancellationToken ct)
    {
        var sessionFilter = Builders<CalendarSession>.Filter.And(
            Builders<CalendarSession>.Filter.Ne(s => s.Status, "CANCELLED"),
            Builders<CalendarSession>.Filter.Gte(s => s.EndTime, windowStart),
            Builders<CalendarSession>.Filter.Lt(s => s.EndTime, windowEnd));

        return _sessions.Find(sessionFilter).ToListAsync(ct);
    }

    public Task<List<Attendance>> ForReviewAsync(List<string> sessionIds, string tag, CancellationToken ct)
    {
        var settledFilter = Builders<Attendance>.Filter.Or(
            Builders<Attendance>.Filter.Eq(a => a.AmountDueAtStudio, null),
            Builders<Attendance>.Filter.Lte(a => a.AmountDueAtStudio, 0m));

        // Attendances on those sessions that were checked-in, settled, have an
        // email, and haven't been processed for a review request yet.
        var attendanceFilter = Builders<Attendance>.Filter.And(
            Builders<Attendance>.Filter.In(a => a.CalendarSessionId, sessionIds),
            Builders<Attendance>.Filter.In(a => a.Status, new[] { "CHECKED_IN" }),
            settledFilter,
            Builders<Attendance>.Filter.Ne(a => a.ClientEmail, null),
            Builders<Attendance>.Filter.Not(Builders<Attendance>.Filter.AnyEq(a => a.RemindersSent, tag)));

        return _attendances.Find(attendanceFilter).ToListAsync(ct);
    }

    public async Task<bool> IsFirstAttendedClassAsync(string clientId, DateTime thisSessionStart, CancellationToken ct)
    {
        var clientAttendances = await _attendances.Find(Builders<Attendance>.Filter.And(
            Builders<Attendance>.Filter.Eq(a => a.ClientId, clientId),
            Builders<Attendance>.Filter.In(a => a.Status, new[] { "CHECKED_IN" }))).ToListAsync(ct);

        var otherSessionIds = clientAttendances
            .Where(a => !string.IsNullOrWhiteSpace(a.CalendarSessionId))
            .Select(a => a.CalendarSessionId!)
            .Distinct()
            .ToList();

        if (otherSessionIds.Count == 0) return true;

        var attendedSessions = await _sessions
            .Find(Builders<CalendarSession>.Filter.In(s => s.Id, otherSessionIds))
            .ToListAsync(ct);

        return !attendedSessions.Any(s => s.StartTime < thisSessionStart);
    }

    public Task<List<CalendarSession>> InstructorsDueAsync(DateTime windowStart, DateTime windowEnd, CancellationToken ct)
    {
        var filter = Builders<CalendarSession>.Filter.And(
            Builders<CalendarSession>.Filter.Eq(s => s.Status, "SCHEDULED"),
            Builders<CalendarSession>.Filter.Gte(s => s.StartTime, windowStart),
            Builders<CalendarSession>.Filter.Lt(s => s.StartTime, windowEnd),
            Builders<CalendarSession>.Filter.Eq(s => s.InstructorReminderSent, false));

        return _sessions.Find(filter).ToListAsync(ct);
    }

    public Task MarkInstructorAsync(string sessionId, CancellationToken ct)
    {
        return _sessions.UpdateOneAsync(s => s.Id == sessionId,
            Builders<CalendarSession>.Update.Set(s => s.InstructorReminderSent, true), cancellationToken: ct);
    }

    public Task MarkAsync(string attendanceId, string tag, CancellationToken ct)
    {
        return _attendances.UpdateOneAsync(a => a.Id == attendanceId,
            Builders<Attendance>.Update.Push(a => a.RemindersSent, tag), cancellationToken: ct);
    }

    public async Task<Attendance?> LastCheckInAsync(string clientId, CancellationToken ct)
    {
        return await _attendances.Find(a => a.ClientId == clientId && a.Status == "CHECKED_IN")
            .SortByDescending(a => a.BookedAt).Limit(1).FirstOrDefaultAsync(ct);
    }

    public async Task<Dictionary<string, int>> CheckInCountsAsync(CancellationToken ct)
    {
        var counts = new Dictionary<string, int>();
        var grouped = await _attendances.Aggregate()
            .Match(Builders<Attendance>.Filter.Eq(a => a.Status, "CHECKED_IN"))
            .Group(new BsonDocument { { "_id", "$ClientId" }, { "n", new BsonDocument("$sum", 1) } })
            .ToListAsync(ct);
        foreach (var g in grouped)
        {
            var id = g["_id"];
            var key = id.IsObjectId ? id.AsObjectId.ToString() : (id.IsString ? id.AsString : null);
            if (key != null) counts[key] = g["n"].ToInt32();
        }
        return counts;
    }
}
