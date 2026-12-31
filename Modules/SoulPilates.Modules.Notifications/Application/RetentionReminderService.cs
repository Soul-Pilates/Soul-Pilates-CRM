using SoulPilates.Modules.Notifications.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace SoulPilates.Modules.Notifications.Application;

/// <summary>
/// Issue #5 — retention check-in reminders.
///
/// <para>
/// Twin of <see cref="ReminderService"/>, but the "due window" semantic is
/// inverted: instead of "session starts in N hours", it's "last check-in was
/// N days ago and the package still has credits". Each window label (e.g.
/// <c>"14d"</c>) is tracked on <see cref="ClientPackage.RetentionRemindersSent"/>
/// so re-running the job is safe — every package + window pair is emailed at
/// most once. Settings come from <see cref="GlobalSettings"/> so the studio
/// can tweak cadence + windows live without redeploys.
/// </para>
///
/// <para>
/// Send-then-tag ordering: the email goes out first, then the tag is
/// $push-appended. If the SMTP call throws, we leave the tag off so the next
/// tick retries.
/// </para>
///
/// <para>
/// SPM — PER-CLIENT win-back throttle. The per-package x per-window
/// <see cref="ClientPackage.RetentionRemindersSent"/> tag over-sent: a client
/// with several active packages got one email per package per window, and the
/// tag never cleared on a return booking. The authoritative gate is now
/// <see cref="Client.WinBackEmailSentAt"/> — at most ONE win-back per lapse per
/// CLIENT. On a successful send we stamp the client (NOT the package). A genuine
/// new booking (WALK_IN/ONLINE create paths in SchedulingService/PaymentService)
/// resets the stamp to null, re-arming a future win-back. The package tag is now
/// used only to stop re-querying packages whose client has no email / opted out.
/// </para>
/// </summary>
internal class RetentionReminderService : IRetentionReminderService
{
    private readonly IRetentionPackages _packages;
    private readonly IReminderSchedule _attendances;
    private readonly IEmailClients _clients;
    private readonly IEmailService _emailService;
    private readonly ISettingsService _settings;
    private readonly ILogger<RetentionReminderService> _logger;
    private readonly string _publicBaseUrl;

    public RetentionReminderService(
        IEmailClients clients,
        IRetentionPackages packages,
        IReminderSchedule attendances,
        IEmailService emailService,
        ISettingsService settings,
        ILogger<RetentionReminderService> logger,
        IConfiguration configuration)
    {
        _packages = packages;
        _attendances = attendances;
        _clients = clients;
        _emailService = emailService;
        _settings = settings;
        _logger = logger;
        var rawBase = configuration["PublicSite:BaseUrl"];
        _publicBaseUrl = string.IsNullOrWhiteSpace(rawBase) ? "http://localhost:4321" : rawBase.TrimEnd('/');
    }

    public async Task<int> SendDueRemindersAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        var s = await _settings.GetAsync(ct);
        if (!s.EnableRetentionReminders) return 0;

        var windows = (s.RetentionReminderWindows ?? new())
            .Select(w => (Tag: w, Days: ParseDays(w)))
            .Where(p => p.Days > 0)
            .OrderByDescending(p => p.Days) // Send the largest-gap reminder first so older inactivity gets the firmer copy.
            .ToList();

        if (windows.Count == 0) return 0;

        var sent = 0;
        foreach (var (tag, days) in windows)
        {
            // A package is eligible for window `tag` when:
            //   - It is currently active (status ACTIVE/LOW_BALANCE — not expired/completed).
            //   - CreditsRemaining ≥ configured floor — exhausted packs belong on a re-buy nudge, not a retention nudge.
            //   - Its last CHECKED_IN attendance is older than `days` (or there's no check-in ever).
            //   - This `tag` is not already on RetentionRemindersSent.
            await foreach (var pkg in _packages.EligibleAsync(s.RetentionReminderMinCreditsRemaining, tag, ct))
            {
                if (ct.IsCancellationRequested) return sent;

                // Most-recent CHECKED_IN attendance for this client. We sort by BookedAt;
                // the booking flow stamps BookedAt at booking time and we have no separate
                // "checked-in at" column, so this is the best proxy. If a client has never
                // checked in we treat ActivationDate as their effective start.
                var lastCheckIn = await _attendances.LastCheckInAsync(pkg.ClientId, ct);

                var anchor = lastCheckIn?.BookedAt ?? pkg.ActivationDate;
                var inactiveDays = (nowUtc - anchor).TotalDays;
                if (inactiveDays < days) continue;

                var client = await _clients.GetAsync(pkg.ClientId, ct);
                if (client is null || string.IsNullOrWhiteSpace(client.Email) || client.RetentionRemindersOptedOut)
                {
                    // No email, or opted-out = silently tag so we don't re-query forever, skip the send.
                    await _packages.TagSentAsync(pkg.Id!, tag, ct);
                    continue;
                }

                // ── Per-client win-back throttle (SPM) ─────────────────────
                // At most ONE win-back per lapse per CLIENT — regardless of how
                // many active packages or windows match. If we've already
                // stamped WinBackEmailSentAt for the current lapse, suppress the
                // send for every remaining package/window. A GENUINE new booking
                // clears the stamp (SchedulingService/PaymentService WALK_IN/
                // ONLINE create paths), re-arming a future win-back. We do NOT
                // tag the package here: the per-client stamp is the authoritative
                // gate, and a package tag would wrongly survive a booking reset.
                // (An already-throttled client's packages simply re-match the
                // filter each tick and short-circuit here on a cheap _id lookup.)
                if (client.WinBackEmailSentAt.HasValue) continue;

                try
                {
                    // Ensure a stable, unguessable token for the one-click unsubscribe link.
                    var unsubToken = client.UnsubscribeToken;
                    if (string.IsNullOrWhiteSpace(unsubToken))
                    {
                        unsubToken = Guid.NewGuid().ToString("N");
                        await _clients.SaveTokenAsync(client.Id!, unsubToken, ct);
                    }
                    var unsubUrl = $"{_publicBaseUrl}/api/retention/unsubscribe?token={unsubToken}";

                    var subject = $"We miss you at Soul Pilates";
                    var heading = $"Hi {FirstName(client.FullName)}, your mat is waiting";
                    var expiryLine = pkg.ExpiryDate.HasValue
                        ? $" (expires {pkg.ExpiryDate.Value:MMM d})"
                        : string.Empty;
                    var body =
                        $"It's been about {Math.Floor(inactiveDays):0} days since your last class and your package " +
                        $"still has {pkg.CreditsRemaining} credit{(pkg.CreditsRemaining == 1 ? "" : "s")}" +
                        $"{expiryLine}. Pick a class that fits your week — we'd love to see you on the reformer." +
                        $"\n\nPrefer not to receive these check-in reminders? Unsubscribe: {unsubUrl}";
                    await _emailService.SendGenericAsync(
                        client.Email,
                        subject,
                        heading,
                        body,
                        ctaUrl: $"{_publicBaseUrl}/schedule",
                        ctaLabel: "Book a class");

                    // Stamp the per-CLIENT throttle (not the package) so this
                    // lapse is now covered across all of the client's packages.
                    await _clients.MarkWinBackSentAsync(client.Id!, nowUtc, ct);
                    sent++;
                }
                catch (Exception ex)
                {
                    // Leave the tag off so the next tick retries. We log per-package
                    // rather than rethrow because one bad address shouldn't halt the
                    // remaining fan-out.
                    _logger.LogWarning(ex,
                        "RetentionReminderService email send failed for package {PackageId} window {Tag}",
                        pkg.Id, tag);
                }
            }
        }

        if (sent > 0)
            _logger.LogInformation("RetentionReminderService dispatched {Count} emails at {Now:o}", sent, nowUtc);
        return sent;
    }

    public async Task<bool> UnsubscribeByTokenAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        return await _clients.UnsubscribeAsync(token, ct);
    }

    /// <summary>
    /// Parse window-tag strings of the form <c>"14d"</c> / <c>"30d"</c> into a day count.
    /// Unknown / unparseable tags return 0 so the dispatcher skips them defensively
    /// rather than crashing — this keeps the admin UI honest if a typo sneaks in.
    /// </summary>
    private static int ParseDays(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return 0;
        var t = tag.Trim().ToLowerInvariant();
        var suffix = t.EndsWith("d") ? t[..^1] : t;
        return int.TryParse(suffix, out var n) && n > 0 ? n : 0;
    }

    private static string FirstName(string? full) =>
        string.IsNullOrWhiteSpace(full) ? "there" : full.Split(' ')[0];
}
