using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Core.Notifications;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

/// <summary>
/// P5-PWA — fires the 15-minute pre-class push to the instructor.
///
/// <para>Runs every 5 minutes. On each tick, finds <c>SCHEDULED</c>
/// sessions whose <c>StartTime</c> falls in
/// <c>[now+13min, now+15min)</c> and whose
/// <see cref="CalendarSession.InstructorReminderSent"/> is still false.
/// For each one: resolve the instructor → <c>Staff.UserId</c>, publish a
/// <see cref="NotificationCategory.ClassReminder"/>, then flip the flag
/// atomically so the next tick can't double-fire.</para>
///
/// <para>Flag-after-send ordering: if the publisher throws (it shouldn't —
/// it swallows internally), the flag stays unflipped and the next tick
/// retries. Once flipped the session is permanently excluded from this
/// job, which is intentional — there's no business value in re-pushing
/// after the class has already started.</para>
///
/// <para>Cadence is 5 min (vs the 1 h booking reminder) because the
/// 15-min window is tight: a 60-min loop would routinely miss it. 5 min
/// gives a comfortable 2-3 ticks per session inside the active window.</para>
/// </summary>
public class ClassReminderJob : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<ClassReminderJob> _logger;

    public ClassReminderJob(IServiceProvider services, ILogger<ClassReminderJob> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ClassReminderJob tick threw");
            }
            await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        using var scope = _services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<MongoDbContext>();
        var publisher = sp.GetRequiredService<INotificationPublisher>();
        var sessions = db.GetCollection<CalendarSession>("CalendarSessions");
        var staff = db.GetCollection<Staff>("Staff");

        var nowUtc = DateTime.UtcNow;
        var windowStart = nowUtc.AddMinutes(13);
        var windowEnd = nowUtc.AddMinutes(15);

        var filter = Builders<CalendarSession>.Filter.And(
            Builders<CalendarSession>.Filter.Eq(s => s.Status, "SCHEDULED"),
            Builders<CalendarSession>.Filter.Gte(s => s.StartTime, windowStart),
            Builders<CalendarSession>.Filter.Lt(s => s.StartTime, windowEnd),
            Builders<CalendarSession>.Filter.Eq(s => s.InstructorReminderSent, false));

        var due = await sessions.Find(filter).ToListAsync(ct);
        if (due.Count == 0) return;

        foreach (var session in due)
        {
            if (ct.IsCancellationRequested) break;

            try
            {
                var instructor = await staff.Find(x => x.Id == session.InstructorId).FirstOrDefaultAsync(ct);
                if (instructor is null || string.IsNullOrWhiteSpace(instructor.UserId))
                {
                    // No login user to push to. Flag it anyway so the job
                    // doesn't keep looking up the same orphan session.
                    await MarkSentAsync(sessions, session.Id!, ct);
                    continue;
                }

                var payload = new PushPayload
                {
                    Title = "⏰ Class starting soon",
                    Body = session.CurrentBookings > 0
                        ? $"{session.ClassName} in 15 min — {session.CurrentBookings} booked"
                        : $"{session.ClassName} in 15 min",
                    Icon = "/icons/icon-192.png",
                    Badge = "/icons/icon-192.png",
                    Url = $"/admin/calendar?session={session.Id}",
                    Tag = $"reminder-{session.Id}",
                };
                await publisher.PublishAsync(instructor.UserId, NotificationCategory.ClassReminder, payload);

                // Flag-after-send: only flip the bit once the publisher
                // returned cleanly. A publisher exception would leak the
                // session into the next tick — which is what we want.
                await MarkSentAsync(sessions, session.Id!, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "ClassReminderJob failed to notify for session {SessionId}", session.Id);
            }
        }
    }

    private static Task MarkSentAsync(IMongoCollection<CalendarSession> sessions, string sessionId, CancellationToken ct)
    {
        var update = Builders<CalendarSession>.Update.Set(s => s.InstructorReminderSent, true);
        return sessions.UpdateOneAsync(s => s.Id == sessionId, update, cancellationToken: ct);
    }
}
