using SoulPilates.Modules.Notifications.Contracts;
using Microsoft.Extensions.Logging;

namespace SoulPilates.Modules.Notifications.Application;

/// <summary>
/// Sends a one-time congratulatory email when a client first reaches VIP or
/// Super VIP. Tier is computed the SAME way as the clients list
/// (spend + checked-in class count vs the admin VIP thresholds). Each client's
/// highest-notified tier is stamped on <see cref="Client.VipTierNotified"/> so
/// the email is sent exactly once per upgrade.
/// </summary>
internal class VipEmailService : IVipEmailService
{
    private readonly IEmailClients _clients;
    private readonly IReminderSchedule _schedule;
    private readonly ISettingsService _settings;
    private readonly IEmailService _email;
    private readonly ILogger<VipEmailService> _logger;

    public VipEmailService(IEmailClients clients, IReminderSchedule schedule, ISettingsService settings, IEmailService email, ILogger<VipEmailService> logger)
    {
        _clients = clients;
        _schedule = schedule;
        _settings = settings;
        _email = email;
        _logger = logger;
    }

    private static int Rank(string? tier) => tier switch { "SUPER_VIP" => 2, "VIP" => 1, _ => 0 };

    private static string Tier(GlobalSettings s, decimal lifetime, int attended)
    {
        if (!s.EnableVipProgram) return "";
        if (lifetime >= s.SuperVipMinimumSpend && attended >= s.SuperVipMinimumClasses) return "SUPER_VIP";
        if (lifetime >= s.VipMinimumSpend) return "VIP";
        return "";
    }

    public async Task<int> SendDueVipEmailsAsync(CancellationToken ct)
    {
        var settings = await _settings.GetAsync(ct);
        if (!settings.EnableVipProgram) return 0;

        // Checked-in class count per client (drives the Super VIP min-classes gate).
        var counts = await _schedule.CheckInCountsAsync(ct);

        var clients = await _clients.VipCandidatesAsync(ct);

        var sent = 0;
        foreach (var c in clients)
        {
            if (ct.IsCancellationRequested) break;
            if (string.IsNullOrWhiteSpace(c.Email) || string.IsNullOrEmpty(c.Id)) continue;

            var attended = counts.GetValueOrDefault(c.Id, 0);
            var tier = Tier(settings, c.LifetimeValue, attended);
            if (Rank(tier) <= Rank(c.VipTierNotified)) continue; // no new achievement

            try
            {
                if (tier == "SUPER_VIP")
                    await _email.SendSuperVipEmailAsync(c.Email, c.FullName);
                else
                    await _email.SendVipEmailAsync(c.Email, c.FullName);

                // Stamp AFTER a successful send so a failure retries next tick.
                await _clients.MarkVipAsync(c.Id!, tier, ct);
                sent++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "VipEmailService failed for client {ClientId} ({Email})", c.Id, c.Email);
            }
        }

        if (sent > 0)
            _logger.LogInformation("VipEmailService sent {Count} VIP achievement emails", sent);
        return sent;
    }
}
