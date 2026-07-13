using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Reporting;

namespace SoulPilates.Migration.Commands;

/// <summary>
/// Seeds <see cref="GlobalSettings.CompanySchedule"/> from the SimplyBook
/// schedule export analysed in <c>detailed_hours.md</c>.
///
/// <list type="bullet">
/// <item><b>Company Hours</b>: Mon–Sat, two windows — 08:00–12:00
///   and 13:00–20:00 (lunch break 12–13). Sunday omitted = closed.</item>
/// <item><b>Special Days</b>:
///   Holidays: 2026-02-16 → 2026-02-19 (Company Special Day Off).
///   DateOverride: 2026-05-31 (Special Working Sunday — open with normal hours).</item>
/// </list>
///
/// Idempotent: re-running always writes the latest config.
/// </summary>
internal sealed class ScheduleSeedCommand : IMigrationCommand
{
    private readonly IMongoCollection<GlobalSettings> _settings;

    public ScheduleSeedCommand(MongoDbContext db)
    {
        _settings = db.GetCollection<GlobalSettings>("Settings");
    }

    public string Name => "schedule-seed";

    public string Description =>
        "Seed GlobalSettings.CompanySchedule from the SimplyBook schedule export (hours, holidays, overrides).";

    public async Task<MigrationReport> RunAsync(string? csvPath, bool commit, CancellationToken ct)
    {
        var report = new MigrationReport { CommandName = Name, Committed = commit };

        // ── Build the standard Mon–Sat DayHours (two windows, lunch break) ───
        // 08:00–12:00  |  lunch  |  13:00–20:00
        static DayHours StandardDay() => new()
        {
            Open = "08:00",  // fallback single-window open (unused when Windows is set)
            Close = "20:00", // fallback single-window close
            Windows = new List<TimeWindow>
            {
                new() { Open = "08:00", Close = "12:00" }, // morning
                new() { Open = "13:00", Close = "20:00" }, // afternoon / evening
            },
        };

        // ── Helper: build the same day-hours for a range of DayOfWeek ints ───
        static Dictionary<int, DayHours> WeekdayMap(DayHours hours, params int[] days)
        {
            var d = new Dictionary<int, DayHours>();
            foreach (var day in days) d[day] = hours;
            return d;
        }

        // ── Company Operating Hours ──────────────────────────────────────────────────────────
        // Mon(1)–Sat(6) open. Sunday(0) absent = closed.
        var companyWeeklyHours = WeekdayMap(
            StandardDay(),
            1, 2, 3, 4, 5, 6 // Mon → Sat
        );

        // ── Special Days ───────────────────────────────────────────────────────
        // Holidays: Feb 16–19 are Company Special Days Off.
        var holidays = new List<HolidayEntry>
        {
            new() { Date = "2026-02-16", Label = "Company Special Day Off" },
            new() { Date = "2026-02-17", Label = "Company Special Day Off" },
            new() { Date = "2026-02-18", Label = "Company Special Day Off" },
            new() { Date = "2026-02-19", Label = "Company Special Day Off" },
        };

        // DateOverride: May 31 is a Special Working Sunday (normally closed).
        var dateOverrides = new List<DateOverride>
        {
            new()
            {
                Date = "2026-05-31",
                Open = "08:00",
                Close = "20:00",
                Windows = new List<TimeWindow>
                {
                    new() { Open = "08:00", Close = "12:00" },
                    new() { Open = "13:00", Close = "20:00" },
                },
                Note = "Company Special Working Day (Sunday override)",
            },
        };

        // ── Compose the full config ────────────────────────────────────────────────────────────
        var schedule = new CompanyScheduleConfig
        {
            WeeklyHours   = companyWeeklyHours,
            Holidays      = holidays,
            DateOverrides = dateOverrides,
        };

        // ── Print preview ─────────────────────────────────────────────────────
        Console.WriteLine("  Company hours (Mon–Sat):");
        Console.WriteLine("    08:00–12:00  |  Lunch  |  13:00–20:00");
        Console.WriteLine("    Sunday: CLOSED");
        Console.WriteLine("  Holidays:");
        foreach (var h in holidays)
            Console.WriteLine($"    {h.Date}  {h.Label}");
        Console.WriteLine("  Date overrides:");
        Console.WriteLine("    2026-05-31  Special Working Sunday (08:00–20:00, lunch break)");

        if (!commit)
        {
            report.Updated++;
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        // ── Apply to the single GlobalSettings document ───────────────────────
        // NOTE: We load + mutate + replace rather than using a targeted Update.Set
        // because MongoDB BSON serialisation of Dictionary<int, ...> keys requires
        // the full document round-trip (int keys can't be used in dot-notation paths).
        var existing = await _settings.Find(_ => true).FirstOrDefaultAsync(ct);
        if (existing is null)
        {
            report.AddIssue(0, null, MigrationIssueSeverity.Error,
                "GlobalSettings document not found. Run staff-seed first.");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        existing.CompanySchedule = schedule;
        existing.UpdatedAt = DateTime.UtcNow;

        await _settings.ReplaceOneAsync(s => s.Id == existing.Id, existing, cancellationToken: ct);

        Console.WriteLine("\n  ✓ GlobalSettings.CompanySchedule updated.");
        report.Updated++;

        report.FinishedAt = DateTime.UtcNow;
        return report;
    }
}
