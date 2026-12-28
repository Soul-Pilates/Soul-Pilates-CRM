using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Core.Notifications;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

internal sealed class ClientActivity(MongoDbContext db) : IClientActivity
{
    private readonly IMongoCollection<Attendance> _attendances = db.GetCollection<Attendance>("Attendances");
    private readonly IMongoCollection<ClientPackage> _packages = db.GetCollection<ClientPackage>("ClientPackages");

    /// <summary>
    /// Active remaining credits per client, split into (group, mat, private).
    /// MIXED packages count as group (they're usable for group/mat classes).
    /// </summary>
    public async Task<Dictionary<string, (int group, int mat, int priv)>> GetActiveCreditsByClientAsync()
    {
        var packages = await _packages.Find(p => p.CreditsRemaining > 0).ToListAsync();
        var result = new Dictionary<string, (int group, int mat, int priv)>();
        foreach (var grp in packages.GroupBy(p => p.ClientId))
        {
            if (string.IsNullOrEmpty(grp.Key)) continue;
            int g = 0, m = 0, pr = 0;
            foreach (var p in grp)
            {
                switch ((p.Format ?? "").ToUpperInvariant())
                {
                    case "MAT": m += p.CreditsRemaining; break;
                    case "PRIVATE": pr += p.CreditsRemaining; break;
                    default: g += p.CreditsRemaining; break; // GROUP, MIXED, other
                }
            }
            result[grp.Key] = (g, m, pr);
        }
        return result;
    }

    /// <summary>Checked-in class count for one client (drives the Super VIP tier).</summary>
    public async Task<int> GetCheckedInCountAsync(string clientId) =>
        (int)await _attendances.CountDocumentsAsync(a => a.ClientId == clientId && a.Status == "CHECKED_IN");

    /// <summary>Checked-in class counts for every client in one aggregation (clientId → count).</summary>
    public async Task<Dictionary<string, int>> GetCheckedInCountsAsync()
    {
        var grouped = await _attendances.Aggregate()
            .Match(Builders<Attendance>.Filter.Eq(a => a.Status, "CHECKED_IN"))
            .Group(a => a.ClientId, g => new { ClientId = g.Key, Count = g.Count() })
            .ToListAsync();
        return grouped
            .Where(x => !string.IsNullOrEmpty(x.ClientId))
            .ToDictionary(x => x.ClientId!, x => x.Count);
    }

    /// <summary>
    /// Most recent visit (checked-in/arrived attendance) per client — used to rank
    /// quick-search results so recently-active clients surface first.
    /// </summary>
    public async Task<Dictionary<string, DateTime>> GetLastVisitByClientAsync()
    {
        var grouped = await _attendances.Aggregate()
            .Match(Builders<Attendance>.Filter.In(a => a.Status, new[] { "CHECKED_IN", "ARRIVED" }))
            .Group(a => a.ClientId, g => new { ClientId = g.Key, Last = g.Max(a => a.BookedAt) })
            .ToListAsync();
        return grouped
            .Where(x => !string.IsNullOrEmpty(x.ClientId))
            .ToDictionary(x => x.ClientId!, x => x.Last);
    }
}

internal sealed class ClientNotifier(INotificationPublisher notifications) : IClientNotifier
{
    public async Task NotifyNewClientAsync(Client client)
    {
        var payload = new PushPayload
        {
            Title = "New client added",
            Body  = $"{client.FullName} - {client.PhoneCountryCode}{client.PhoneNumber}",
            Icon  = "/icons/icon-192.png",
            Badge = "/icons/icon-192.png",
            Url   = $"/admin/client-profile?id={client.Id}",
            Tag   = $"newclient-{client.Id}",
        };
        await notifications.PublishToRolesAsync(
            new[] { "Admin", "Manager", "Owner" },
            NotificationCategory.NewClient,
            payload);
    }
}
