using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

/// <summary>
/// Periodic background job that auto-transitions past-due
/// <see cref="CalendarSession"/> rows from <c>SCHEDULED</c> to their
/// final status:
/// <list type="bullet">
///   <item><c>COMPLETED</c> — the session's EndTime has passed AND at
///         least one attendee checked in (ARRIVED / CHECKED_IN).</item>
///   <item><c>NO_SHOW</c> — the session's EndTime has passed but zero
///         attendees were present (all still BOOKED, CANCELLED, etc.).</item>
/// </list>
/// Runs every 15 minutes. Idempotent — re-runs skip already-finalised
/// sessions. Block slots (<c>Origin == "BLOCK"</c>) and cancelled sessions
/// are excluded from transition.
/// </summary>
public class SessionCompletionBackgroundService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<SessionCompletionBackgroundService> _logger;

    public SessionCompletionBackgroundService(
        IServiceProvider services,
        ILogger<SessionCompletionBackgroundService> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Small initial delay so the app finishes booting before we
        // start hammering MongoDB.
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<MongoDbContext>();
                var scheduling = scope.ServiceProvider.GetRequiredService<ISchedulingService>();
                await TransitionPastSessionsAsync(db, scheduling, stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SessionCompletionBackgroundService tick threw");
            }

            await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken);
        }
    }

    private async Task TransitionPastSessionsAsync(
        MongoDbContext db,
        ISchedulingService schedulingService,
        CancellationToken ct)
    {
        var sessions = db.GetCollection<CalendarSession>("CalendarSessions");
        var attendances = db.GetCollection<Attendance>("Attendances");
        var now = DateTime.UtcNow;

        // Find all SCHEDULED sessions whose EndTime is in the past.
        // Exclude standalone blocks only. Freelance sessions flow through the
        // same completion job so studio-rental credits can be debited from the
        // real attended headcount even when the class was created in Calendar.
        var pastDue = await sessions
            .Find(s => s.Status == "SCHEDULED"
                    && s.EndTime <= now
                    && s.Origin != "BLOCK")
            .ToListAsync(ct);

        if (pastDue.Count == 0) return;

        int completed = 0, noShow = 0;

        foreach (var session in pastDue)
        {
            var arrivedAttendances = await attendances
                .Find(a => a.CalendarSessionId == session.Id
                        && (a.Status == "CHECKED_IN" || a.Status == "ARRIVED"))
                .ToListAsync(ct);

            var hasArrived = arrivedAttendances.Count > 0;
            var arrivedHeadcount = arrivedAttendances.Sum(a => Math.Max(1, a.Quantity));
            var recordedFreelanceHeadcount = session.FreelanceHeadcount.GetValueOrDefault();

            if (session.IsFreelance && (hasArrived || recordedFreelanceHeadcount > 0))
            {
                await schedulingService.CompleteFreelanceSessionAsync(
                    session.Id!,
                    recordedFreelanceHeadcount > 0 ? recordedFreelanceHeadcount : arrivedHeadcount);
                completed++;
                continue;
            }

            if (session.IsFreelance)
            {
                // Studio rentals can be settled from a headcount-only flow, so
                // leave them SCHEDULED until staff records/finalizes the count.
                continue;
            }

            var newStatus = hasArrived ? "COMPLETED" : "NO_SHOW";

            await sessions.UpdateOneAsync(
                s => s.Id == session.Id,
                Builders<CalendarSession>.Update
                    .Set(s => s.Status, newStatus)
                    .Set(s => s.UpdatedAt, now),
                cancellationToken: ct);

            if (hasArrived) completed++;
            else noShow++;
        }

        if (completed > 0 || noShow > 0)
        {
            _logger.LogInformation(
                "SessionCompletion: transitioned {Total} sessions → {Completed} COMPLETED, {NoShow} NO_SHOW",
                pastDue.Count, completed, noShow);
        }
    }
}
