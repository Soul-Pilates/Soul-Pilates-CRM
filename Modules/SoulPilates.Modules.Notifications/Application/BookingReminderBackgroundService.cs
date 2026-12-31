using SoulPilates.Modules.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SoulPilates.Modules.Notifications.Application;

/// <summary>
/// P3-S08 — hosted background job that drives
/// <see cref="IReminderService.SendDueRemindersAsync"/> on an hourly
/// cadence. Twin of <see cref="PackageExpiryBackgroundService"/> —
/// identical lifetime + DI pattern, different downstream service.
/// </summary>
internal class BookingReminderBackgroundService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<BookingReminderBackgroundService> _logger;

    public BookingReminderBackgroundService(
        IServiceProvider services,
        ILogger<BookingReminderBackgroundService> logger)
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
                var reminderService = scope.ServiceProvider.GetRequiredService<IReminderService>();
                await reminderService.SendDueRemindersAsync(DateTime.UtcNow, stoppingToken);
            }
            catch (Exception ex)
            {
                // Top-level guard — a fault here would tear down the
                // hosted service for the rest of the process. Log and
                // wait for the next tick.
                _logger.LogError(ex, "BookingReminderBackgroundService tick threw");
            }

            // Hourly cadence. Matches P3-S08 Q3-S08-2 = A (hourly).
            // PackageExpiryBackgroundService uses 12h; this job
            // exercises a tighter window so it runs more often.
            await Task.Delay(TimeSpan.FromMinutes(60), stoppingToken);
        }
    }
}
