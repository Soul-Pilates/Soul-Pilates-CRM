using MongoDB.Driver;
using SoulPilates.Modules.Clients.Contracts;

namespace SoulPilates.Modules.Clients.Application;

internal sealed class ClientDirectory(IMongoDatabase db) : IClientDirectory
{
    private readonly IMongoCollection<Client> _clients = db.GetCollection<Client>("Clients");

    public async Task<Client?> FindByPhoneAsync(string phone, string? countryCode)
    {
        var client = await _clients.Find(c => c.PhoneNumber == phone).FirstOrDefaultAsync();
        if (client != null || string.IsNullOrWhiteSpace(countryCode)) return client;
        return await _clients.Find(c => c.PhoneCountryCode == countryCode && c.PhoneNumber == phone).FirstOrDefaultAsync();
    }

    public async Task<Client?> FindByEmailAsync(string email)
    {
        var pattern = new MongoDB.Bson.BsonRegularExpression(
            "^" + System.Text.RegularExpressions.Regex.Escape(email) + "$", "i");
        return await _clients.Find(Builders<Client>.Filter.Regex(c => c.Email, pattern)).FirstOrDefaultAsync();
    }

    public Task InsertAsync(Client client) => _clients.InsertOneAsync(client);
    public Task<List<Client>> ListForInvitesAsync() => _clients.Find(_ => true).ToListAsync();

    public async Task UpdateProfileAsync(string clientId, string fullName, string? phone, string? country)
    {
        var clientUpdate = Builders<Client>.Update
            .Set(c => c.FullName, fullName)
            .Set(c => c.PhoneNumber, phone)
            .Set(c => c.CountryOfOrigin, country)
            .Set(c => c.UpdatedAt, DateTime.UtcNow);
        await _clients.UpdateOneAsync(c => c.Id == clientId, clientUpdate);
    }

    public async Task ApplyOnboardingAsync(string clientId, DateTime? dateOfBirth, string? medicalHistory, string? referralSource)
    {
        var clientUpdates = new List<UpdateDefinition<Client>>();
        if (dateOfBirth.HasValue)
            clientUpdates.Add(Builders<Client>.Update.Set(c => c.DateOfBirth, dateOfBirth));
        if (!string.IsNullOrWhiteSpace(medicalHistory))
            clientUpdates.Add(Builders<Client>.Update.Set(c => c.MedicalHistory, medicalHistory));
        if (!string.IsNullOrWhiteSpace(referralSource))
            clientUpdates.Add(Builders<Client>.Update.Set(c => c.ReferralSource, referralSource));

        if (clientUpdates.Count > 0)
        {
            await _clients.UpdateOneAsync(c => c.Id == clientId,
                Builders<Client>.Update.Combine(clientUpdates));
        }
    }

    public async Task<string?> EnsureRentalProfileAsync(string? linkedId, string? staffId, string name, string? email, string? phone)
    {
        var client = string.IsNullOrWhiteSpace(linkedId) ? null :
            await _clients.Find(c => c.Id == linkedId).FirstOrDefaultAsync();
        if (client is null)
        {
            client = new Client
            {
                FullName = name, Email = email, PhoneNumber = phone,
                ContactPlatform = "NONE", CountryOfOrigin = "Vietnam",
                IsStudioRentalProfile = true, StudioRentalStaffId = staffId
            };
            await InsertAsync(client);
        }
        else
        {
            await _clients.UpdateOneAsync(c => c.Id == client.Id, Builders<Client>.Update
                .Set(c => c.FullName, name).Set(c => c.Email, email).Set(c => c.PhoneNumber, phone)
                .Set(c => c.IsStudioRentalProfile, true).Set(c => c.StudioRentalStaffId, staffId)
                .Set(c => c.UpdatedAt, DateTime.UtcNow));
        }
        return client.Id;
    }

    public async Task<Client?> GetByIdAsync(string id) =>
        await _clients.Find(c => c.Id == id).FirstOrDefaultAsync();

    public Task ResetWinBackAsync(string clientId) =>
        _clients.UpdateOneAsync(c => c.Id == clientId,
            Builders<Client>.Update.Set(c => c.WinBackEmailSentAt, (DateTime?)null));

    public Task<List<Client>> ListByIdsAsync(IEnumerable<string> ids) =>
        _clients.Find(c => ids.Contains(c.Id!)).ToListAsync();

    public Task<List<string?>> FindIdsByNameAsync(string pattern) =>
        _clients.Find(Builders<Client>.Filter.Regex(c => c.FullName, new MongoDB.Bson.BsonRegularExpression(pattern, "i")))
            .Project(c => c.Id).ToListAsync();

    public Task AdjustLifetimeValueAsync(string id, decimal amount) =>
        _clients.UpdateOneAsync(c => c.Id == id, Builders<Client>.Update.Inc(c => c.LifetimeValue, amount));
}
