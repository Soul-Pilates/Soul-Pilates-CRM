using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Reporting;

namespace SoulPilates.Migration.Commands;

/// <summary>
/// Diagnostic: dumps CalendarSessions for a given date to investigate duplicates.
/// Usage: dotnet run -- diag-sessions --csv 2026-05-21
/// </summary>
internal sealed class DiagSessionsCommand : IMigrationCommand
{
    private readonly IMongoCollection<CalendarSession> _sessions;
    private readonly IMongoCollection<Attendance> _attendances;

    public DiagSessionsCommand(MongoDbContext db)
    {
        _sessions = db.GetCollection<CalendarSession>("CalendarSessions");
        _attendances = db.GetCollection<Attendance>("Attendances");
    }

    public string Name => "diag-sessions";
    public string Description => "Diagnostic: list sessions for a date (pass date as --csv yyyy-MM-dd).";

    public async Task<MigrationReport> RunAsync(string? csvPath, bool commit, CancellationToken ct)
    {
        var report = new MigrationReport { CommandName = Name, Committed = false };

        var dateStr = csvPath?.Trim() ?? "2026-05-21";
        if (!DateTime.TryParse(dateStr, out var date))
        {
            Console.WriteLine($"  Invalid date: {dateStr}");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        var dayStart = date.Date.ToUniversalTime();
        var dayEnd = dayStart.AddDays(1);

        var filter = Builders<CalendarSession>.Filter.Gte(s => s.StartTime, dayStart)
                   & Builders<CalendarSession>.Filter.Lt(s => s.StartTime, dayEnd);

        var sessions = await _sessions.Find(filter).SortBy(s => s.StartTime).ToListAsync(ct);

        Console.WriteLine($"\n  Sessions on {dateStr}: {sessions.Count} total\n");
        Console.WriteLine($"  {"Time",-8} {"Format",-9} {"Class",-30} {"Cap",4} {"Bk",3} {"Status",-11} {"Origin",-14} ID");
        Console.WriteLine(new string('─', 110));

        foreach (var s in sessions)
        {
            var time = s.StartTime.ToLocalTime().ToString("HH:mm");
            Console.WriteLine(
                $"  {time,-8} {s.Format,-9} {s.ClassName,-30} {s.Capacity,4} {s.CurrentBookings,3} {s.Status,-11} {s.Origin,-14} {s.Id}");
        }

        // Check for duplicate private sessions at same time
        var privateGroups = sessions
            .Where(s => s.Format == "PRIVATE")
            .GroupBy(s => s.StartTime)
            .Where(g => g.Count() > 1)
            .ToList();

        if (privateGroups.Count > 0)
        {
            Console.WriteLine($"\n  ⚠ DUPLICATE PRIVATE SESSIONS DETECTED:");
            foreach (var g in privateGroups)
            {
                Console.WriteLine($"\n  Time: {g.Key.ToLocalTime():HH:mm} — {g.Count()} sessions:");
                foreach (var s in g)
                {
                    // Check attendances for each
                    var attCount = await _attendances.CountDocumentsAsync(
                        Builders<Attendance>.Filter.Eq(a => a.CalendarSessionId, s.Id), cancellationToken: ct);
                    Console.WriteLine($"    [{s.Id}] Bookings={s.CurrentBookings} Attendances={attCount} Status={s.Status} Origin={s.Origin}");
                }
            }
        }

        // Also show the blueprint info
        Console.WriteLine($"\n  Private session origins breakdown:");
        var origins = sessions.Where(s => s.Format == "PRIVATE").GroupBy(s => s.Origin);
        foreach (var og in origins)
        {
            Console.WriteLine($"    {og.Key}: {og.Count()}");
        }

        report.FinishedAt = DateTime.UtcNow;
        return report;
    }
}
