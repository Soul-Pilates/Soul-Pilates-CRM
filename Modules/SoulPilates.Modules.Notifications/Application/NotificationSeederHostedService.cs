using SoulPilates.Modules.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SoulPilates.Modules.Notifications.Application;

/// <summary>
/// One-shot startup hosted service that calls
/// <see cref="INotificationRuleService.SeedDefaultsAsync"/> exactly once
/// on boot. Mirrors the lifecycle pattern of
/// <see cref="OwnerSeederHostedService"/> — runs once, exits, never
/// re-triggers. Idempotent: re-runs are safe because the underlying
/// service ignores duplicate-key errors.
/// </summary>
internal class NotificationSeederHostedService : IHostedService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<NotificationSeederHostedService> _logger;

    public NotificationSeederHostedService(
        IServiceProvider services,
        ILogger<NotificationSeederHostedService> logger)
    {
        _services = services;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _services.CreateScope();
            var rules = scope.ServiceProvider.GetRequiredService<INotificationRuleService>();
            var inserted = await rules.SeedDefaultsAsync();
            if (inserted > 0)
                _logger.LogInformation("NotificationSeeder inserted {Count} default rule(s)", inserted);
        }
        catch (Exception ex)
        {
            // Seed failure must not crash the app — the matrix-aware
            // publisher gracefully degrades to "no rule = default on"
            // until the next boot.
            _logger.LogError(ex, "NotificationSeederHostedService failed; continuing with empty matrix");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
