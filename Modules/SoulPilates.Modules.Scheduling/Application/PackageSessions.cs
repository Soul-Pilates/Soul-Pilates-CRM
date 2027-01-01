using MongoDB.Driver;
using SoulPilates.Modules.Scheduling.Contracts;

namespace SoulPilates.Modules.Scheduling.Application;

internal sealed class PackageSessions(IMongoDatabase db) : IPackageSessions
{
    public async Task<PackageSession?> FindAsync(string attendanceId)
    {
        // POS collections store a prefixed attendance ID. Walk-ins use the session ID.
        const string collection = "pos-collect-";
        const string walkIn = "pos-walkin-";
        if (attendanceId.StartsWith(walkIn, StringComparison.Ordinal))
            return await GetSessionAsync(attendanceId[walkIn.Length..]);
        if (attendanceId.StartsWith(collection, StringComparison.Ordinal))
            attendanceId = attendanceId[collection.Length..];
        if (!MongoDB.Bson.ObjectId.TryParse(attendanceId, out _)) return null;

        var att = await db.GetCollection<Attendance>("Attendances")
            .Find(a => a.Id == attendanceId).FirstOrDefaultAsync();
        if (string.IsNullOrWhiteSpace(att?.CalendarSessionId)) return null;
        return await GetSessionAsync(att.CalendarSessionId);
    }

    private async Task<PackageSession?> GetSessionAsync(string sessionId)
    {
        if (!MongoDB.Bson.ObjectId.TryParse(sessionId, out _)) return null;
        var session = await db.GetCollection<CalendarSession>("CalendarSessions")
            .Find(s => s.Id == sessionId).FirstOrDefaultAsync();
        return session == null ? null : new PackageSession(session.ClassName, session.StartTime, session.InstructorName);
    }
}
