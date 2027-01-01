using MongoDB.Driver;
using SoulPilates.Modules.Scheduling.Contracts;

namespace SoulPilates.Modules.Scheduling.Application;

internal sealed class ClientActivity(IMongoDatabase db) : IClientActivity
{
    private readonly IMongoCollection<Attendance> _attendances = db.GetCollection<Attendance>("Attendances");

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
