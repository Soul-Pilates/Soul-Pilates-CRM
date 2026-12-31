using MongoDB.Driver;
using SoulPilates.Modules.Memberships.Contracts;

namespace SoulPilates.Modules.Memberships.Application;

internal sealed class BookingPackages(IMongoDatabase db) : IBookingPackages
{
    private readonly IMongoCollection<ClientPackage> _clientPackages = db.GetCollection<ClientPackage>("ClientPackages");

    public async Task<ClientPackage?> FindValuedAsync(string clientId, string format) =>
        await _clientPackages.Find(p => p.ClientId == clientId && p.Format == format
            && p.FractionalValuePerClass > 0m && (p.Status == "ACTIVE" || p.Status == "LOW_BALANCE"))
            .FirstOrDefaultAsync();

    public async Task GrantBogoAsync(string clientId, string attendanceId)
    {
        var note = "BOGO:" + attendanceId;
        var already = await _clientPackages.Find(p => p.ClientId == clientId && p.SourceNote == note).AnyAsync();
        if (already) return;

        await _clientPackages.InsertOneAsync(new ClientPackage
        {
            ClientId = clientId,
            Format = "GROUP",
            TotalCredits = 1,
            CreditsUsed = 0,
            CreditsRemaining = 1,
            ActivationDate = DateTime.UtcNow,
            ExpiryDate = DateTime.UtcNow.AddDays(7),
            Status = "ACTIVE",
            FractionalValuePerClass = 0m,
            SourceNote = note,
        });
    }

    public async Task<string?> FindRentalPackageAsync(string clientId, string format, int creditsNeeded)
    {
        var noExpiry = Builders<ClientPackage>.Filter.Eq(p => p.ExpiryDate, (DateTime?)null);
        var notExpired = Builders<ClientPackage>.Filter.Gt(p => p.ExpiryDate, DateTime.UtcNow);
        var filter = Builders<ClientPackage>.Filter.And(
            Builders<ClientPackage>.Filter.Eq(p => p.ClientId, clientId),
            Builders<ClientPackage>.Filter.Eq(p => p.Format, format),
            Builders<ClientPackage>.Filter.In(p => p.Status, new[] { "ACTIVE", "LOW_BALANCE" }),
            Builders<ClientPackage>.Filter.Gt(p => p.CreditsRemaining, 0),
            Builders<ClientPackage>.Filter.Or(noExpiry, notExpired)
        );

        var packages = await _clientPackages.Find(filter)
            .SortBy(p => p.ExpiryDate)
            .ThenBy(p => p.ActivationDate)
            .ToListAsync();

        return packages
            .FirstOrDefault(p => creditsNeeded <= 0 || p.CreditsRemaining >= creditsNeeded)
            ?.Id;
    }

    public Task<bool> HasActiveAsync(string clientId) =>
        _clientPackages.Find(p => p.ClientId == clientId && p.Status == "ACTIVE" &&
            p.CreditsRemaining > 0 && (p.ExpiryDate == null || p.ExpiryDate > DateTime.UtcNow)).AnyAsync();

    public async Task<ClientPackage?> GetByIdAsync(string id) =>
        string.IsNullOrWhiteSpace(id) ? null : await _clientPackages.Find(p => p.Id == id).FirstOrDefaultAsync();
}
