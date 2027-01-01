using SoulPilates.Modules.Scheduling.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace SoulPilates.Modules.Scheduling.Application;

/// <summary>
/// Background service that periodically sweeps for abandoned RESERVED
/// attendances and releases their capacity slots. Reads the admin-configured
/// <see cref="GlobalSettings.ReservationExpiryMinutes"/> and
/// <see cref="GlobalSettings.ReservationCleanupIntervalMinutes"/>
/// on each tick so changes take effect without a restart.
///
/// <para>
/// When <see cref="GlobalSettings.EnableReservationSystem"/>
/// is <c>false</c>, the job still runs (to clean up any orphaned rows from
/// before the toggle was flipped) but logs an info message and uses the
/// default 15-minute expiry.
/// </para>
/// </summary>
internal sealed class ReservationCleanupBackgroundService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<ReservationCleanupBackgroundService> _logger;

    /// <summary>Absolute floor — never wait less than 30 seconds between sweeps.</summary>
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(2);
    private const int DefaultExpiryMinutes = 15;

    public ReservationCleanupBackgroundService(
        IServiceProvider services,
        ILogger<ReservationCleanupBackgroundService> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("ReservationCleanupBackgroundService started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            var interval = DefaultInterval;
            try
            {
                using var scope = _services.CreateScope();
                var schedulingService = scope.ServiceProvider.GetRequiredService<ISchedulingService>();
                var settingsService = scope.ServiceProvider.GetRequiredService<ISettingsService>();

                var settings = await settingsService.GetAsync(stoppingToken);
                var expiryMinutes = settings.ReservationExpiryMinutes > 0
                    ? settings.ReservationExpiryMinutes
                    : DefaultExpiryMinutes;

                // Read admin-configured sweep interval
                var configuredInterval = settings.ReservationCleanupIntervalMinutes > 0
                    ? TimeSpan.FromMinutes(settings.ReservationCleanupIntervalMinutes)
                    : DefaultInterval;
                interval = configuredInterval < MinInterval ? MinInterval : configuredInterval;

                var cleaned = await schedulingService.CleanupExpiredReservationsAsync(expiryMinutes);
                if (cleaned > 0)
                {
                    _logger.LogInformation(
                        "Reservation cleanup: released {Count} expired reservation(s) " +
                        "(expiry threshold: {ExpiryMinutes}m).",
                        cleaned, expiryMinutes);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Reservation cleanup sweep failed.");
            }

            await Task.Delay(interval, stoppingToken);
        }
    }
}
