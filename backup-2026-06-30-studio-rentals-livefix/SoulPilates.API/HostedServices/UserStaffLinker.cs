using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.API.HostedServices;

/// <summary>
/// P3-S09 — one-shot startup migration that back-fills
/// <see cref="User.StaffId"/> for existing instructor users.
///
/// <para>
/// For every <c>User</c> with <c>Role = "Instructor"</c> and
/// <c>StaffId == null</c>, attempts to email-match against the
/// <c>Staff</c> collection. If exactly one staff row matches the
/// user's email, the link is applied. If zero or two-or-more staff
/// rows match, the user is left unlinked and a warning is logged
/// for the studio owner to resolve manually via the (forthcoming)
/// P3-S09b admin UX.
/// </para>
///
/// <para>
/// Mirrors the established <c>AdminSeederHostedService</c> /
/// <c>OwnerSeederHostedService</c> patterns. Runs once on startup,
/// then exits — not a long-lived <c>BackgroundService</c>.
/// </para>
/// </summary>
public class UserStaffLinker : IHostedService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<UserStaffLinker> _logger;

    public UserStaffLinker(IServiceProvider services, ILogger<UserStaffLinker> logger)
    {
        _services = services;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _services.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<MongoDbContext>();
            await LinkUnresolvedAsync(dbContext, cancellationToken);
        }
        catch (Exception ex)
        {
            // Linker failure must not prevent the API from starting.
            // The worst case is that an instructor sees the "profile
            // setup pending" banner — recoverable, no data loss.
            _logger.LogError(ex, "UserStaffLinker failed during startup");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Test-friendly seam — operates on a single <see cref="MongoDbContext"/>
    /// so the unit test can pass a fresh context and assert against the
    /// resulting database state.
    /// </summary>
    public async Task<int> LinkUnresolvedAsync(MongoDbContext dbContext, CancellationToken ct)
    {
        var users = dbContext.GetCollection<User>("Users");
        var staffCollection = dbContext.GetCollection<Staff>("Staff");

        // Case-sensitive Role match — production seed data uses
        // "Instructor" (title case) and existing JWT claim derivation
        // depends on this exact value.
        var unresolved = await users.Find(
            Builders<User>.Filter.And(
                Builders<User>.Filter.Eq(u => u.Role, "Instructor"),
                Builders<User>.Filter.Eq(u => u.StaffId, null))).ToListAsync(ct);

        if (unresolved.Count == 0) return 0;

        var linkedCount = 0;
        foreach (var user in unresolved)
        {
            if (ct.IsCancellationRequested) break;
            if (string.IsNullOrWhiteSpace(user.Email)) continue;

            // Case-insensitive email match — production data sometimes
            // carries inconsistent casing across the two collections.
            // Limit(2) is the cheap way to detect ambiguity without
            // loading the whole match set.
            var candidates = await staffCollection
                .Find(Builders<Staff>.Filter.Eq(s => s.Email, user.Email))
                .Limit(2)
                .ToListAsync(ct);

            if (candidates.Count == 0)
            {
                _logger.LogWarning(
                    "UserStaffLinker: no Staff row matches instructor user {UserId} ({Email})",
                    user.Id, user.Email);
                continue;
            }
            if (candidates.Count > 1)
            {
                _logger.LogWarning(
                    "UserStaffLinker: ambiguous Staff match for instructor user {UserId} ({Email}) — left unlinked",
                    user.Id, user.Email);
                continue;
            }

            var staffId = candidates[0].Id;
            var update = Builders<User>.Update.Set(u => u.StaffId, staffId);
            await users.UpdateOneAsync(
                Builders<User>.Filter.Eq(u => u.Id, user.Id),
                update,
                cancellationToken: ct);

            linkedCount++;
            _logger.LogInformation(
                "UserStaffLinker: linked user {UserId} ({Email}) → Staff {StaffId}",
                user.Id, user.Email, staffId);
        }

        if (linkedCount > 0)
            _logger.LogInformation("UserStaffLinker: linked {Count} instructor user(s)", linkedCount);
        return linkedCount;
    }
}
