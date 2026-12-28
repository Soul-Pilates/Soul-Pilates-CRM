using SoulPilates.Modules.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SoulPilates.Modules.Notifications.Application;

/// <summary>
/// Hosted job that drives <see cref="IVipEmailService.SendDueVipEmailsAsync"/>.
/// Ticks a few times a day so VIP / Super VIP congratulations go out shortly
/// after a client crosses the threshold; the per-tier dedup keeps it to one
/// email per upgrade.
/// </summary>
internal class VipEmailBackgroundService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<VipEmailBackgroundService> _logger;

    public VipEmailBackgroundService(IServiceProvider services, ILogger<VipEmailBackgroundService> logger)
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
                using var scope = _services.CreateScope();
                var vip = scope.ServiceProvider.GetRequiredService<IVipEmailService>();
                await vip.SendDueVipEmailsAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "VipEmailBackgroundService tick threw");
            }

            // Every 6 hours — dedup makes extra ticks harmless.
            await Task.Delay(TimeSpan.FromHours(6), stoppingToken);
        }
    }
}
