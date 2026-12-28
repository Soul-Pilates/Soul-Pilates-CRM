using SoulPilates.Modules.Memberships.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace SoulPilates.Modules.Memberships.Application;

internal sealed class PackageExpiryBackgroundService : BackgroundService
{
    private readonly IServiceProvider _services;

    public PackageExpiryBackgroundService(IServiceProvider services)
    {
        _services = services;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            using (var scope = _services.CreateScope())
            {
                var walletService = scope.ServiceProvider.GetRequiredService<IWalletService>();
                await walletService.ExpireOldPackagesAsync();
            }

            // Run check every 12 hours
            await Task.Delay(TimeSpan.FromHours(12), stoppingToken);
        }
    }
}
