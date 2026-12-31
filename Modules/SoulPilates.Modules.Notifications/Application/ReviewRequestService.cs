using SoulPilates.Modules.Notifications.Contracts;
using Microsoft.Extensions.Logging;

namespace SoulPilates.Modules.Notifications.Application;

/// <summary>
/// Post-first-class review request.
///
/// <para>
/// Once per tick: find sessions that ended ~2h ago (a bounded window so a missed
/// tick can still catch up), fan out to the attendances on those sessions, and —
/// for any attendance that is the client's FIRST genuinely-attended class — send
/// the Google review email. To qualify, the attendance must be <c>CHECKED_IN</c>
/// (they actually turned up) AND settled (no balance owed) — so no-shows,
/// cancellations, and unpaid bookings never receive it. Each processed attendance
/// is tagged via an atomic <c>$push</c> so it is never reconsidered.
/// </para>
///
/// <para>
/// "First class" is decided by loading the client's checked-in attendances and
/// checking none of them belongs to a session that started strictly before this
/// one. Because only a client's earliest-ever checked-in class can satisfy that
/// check, and old classes fall outside the candidate window, long-standing clients
/// are never emailed — only genuine first-timers going forward.
/// </para>
/// </summary>
internal class ReviewRequestService : IReviewRequestService
{
    private readonly IEmailService _emailService;
    private readonly ILogger<ReviewRequestService> _logger;

    /// <summary>Tag stored on <see cref="Attendance.RemindersSent"/> once handled.</summary>
    private const string ReviewTag = "review-request";

    private readonly IReminderSchedule _schedule;

    public ReviewRequestService(
        IEmailService emailService,
        ILogger<ReviewRequestService> logger,
        IReminderSchedule schedule)
    {
        _schedule = schedule;
        _emailService = emailService;
        _logger = logger;
    }

    public async Task<int> SendDueRequestsAsync(DateTime nowUtc, CancellationToken cancellationToken)
    {
        // Candidate window: class ended between 2h and 24h ago. The 2h floor is
        // the requested delay; the 24h ceiling bounds the scan and keeps a missed
        // tick recoverable without ever emailing about ancient history.
        var windowEnd = nowUtc.AddHours(-2);
        var windowStart = nowUtc.AddHours(-24);

        var sessions = await _schedule.EndingAsync(windowStart, windowEnd, cancellationToken);
        if (sessions.Count == 0) return 0;

        var sessionsById = sessions.ToDictionary(s => s.Id!);
        var sessionIds = sessionsById.Keys.ToList();

        // "Paid" = nothing still owed at the studio. AmountDueAtStudio is 0 (or null)
        // for package-credit bookings, fully-paid-online bookings, and pay-at-studio
        // bookings once collected on check-in; it stays > 0 only when the customer
        // still owes money. This keeps the review request to attended AND settled
        // first-timers.
        var candidates = await _schedule.ForReviewAsync(sessionIds, ReviewTag, cancellationToken);
        if (candidates.Count == 0) return 0;

        var sentCount = 0;
        foreach (var attendance in candidates)
        {
            if (cancellationToken.IsCancellationRequested) break;
            if (string.IsNullOrWhiteSpace(attendance.ClientEmail)) continue;
            if (string.IsNullOrWhiteSpace(attendance.CalendarSessionId)) continue;
            if (!sessionsById.TryGetValue(attendance.CalendarSessionId, out var session)) continue;

            try
            {
                if (await _schedule.IsFirstAttendedClassAsync(attendance.ClientId, session.StartTime, cancellationToken))
                {
                    await _emailService.SendReviewRequestAsync(
                        attendance.ClientEmail,
                        attendance.ClientName ?? "there");
                    sentCount++;
                }

                // Tag whether or not we emailed (a repeat client is suppressed but
                // must still be marked so we don't re-evaluate them every tick).
                await _schedule.MarkAsync(attendance.Id!, ReviewTag, cancellationToken);
            }
            catch (Exception ex)
            {
                // One bad recipient shouldn't poison the batch. The un-flipped tag
                // means the next tick retries this attendance.
                _logger.LogWarning(ex,
                    "ReviewRequestService failed for attendance {AttendanceId} ({Email})",
                    attendance.Id, attendance.ClientEmail);
            }
        }

        if (sentCount > 0)
            _logger.LogInformation("ReviewRequestService sent {Count} review requests at {Now:o}", sentCount, nowUtc);
        return sentCount;
    }
}
