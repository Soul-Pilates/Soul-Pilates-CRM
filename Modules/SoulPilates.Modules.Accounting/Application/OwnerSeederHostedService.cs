using SoulPilates.Modules.Accounting.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SoulPilates.Modules.Accounting.Application;

/// <summary>
/// On app start, asks <see cref="IOwnerService.SeedDefaultsIfEmptyAsync"/> to
/// populate Santino 49% / Tuan 51% if the OwnerProfiles collection is empty.
/// Strictly idempotent: re-running on every boot is safe because the service
/// short-circuits the moment it sees any existing rows.
/// </summary>
internal sealed class OwnerSeederHostedService : IHostedService
{
    private readonly IServiceProvider _sp;
    private readonly ILogger<OwnerSeederHostedService> _log;

    public OwnerSeederHostedService(IServiceProvider sp, ILogger<OwnerSeederHostedService> log)
    {
        _sp = sp;
        _log = log;
    }

    public async Task StartAsync(CancellationToken ct)
    {
        try
        {
            using var scope = _sp.CreateScope();
            var owners = scope.ServiceProvider.GetRequiredService<IOwnerService>();
            await owners.SeedDefaultsIfEmptyAsync(ct);
        }
        catch (Exception ex)
        {
            // Don't crash the host if seed fails — log and move on. Manual UI seed remains.
            _log.LogWarning(ex, "Owner default seed failed; admin can seed manually via /admin/owners");
        }
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
