using SoulPilates.Modules.Clients.Contracts;
using MongoDB.Driver;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SoulPilates.Modules.Clients.Application;

internal sealed class ClientService : IClientService
{
    private readonly IMongoCollection<Client> _clients;
    private readonly IAuditLogger _audit;
    private readonly IClientNotifier _notifications;
    private readonly IClientCredits _credits;
    private readonly IClientActivity _activity;
    private readonly IClientAccounts _accounts;

    public ClientService(IMongoDatabase db, IAuditLogger audit, IClientNotifier notifications,
        IClientActivity activity, IClientCredits credits, IClientAccounts accounts)
    {
        _clients = db.GetCollection<Client>("Clients");
        _audit = audit;
        _notifications = notifications;
        _activity = activity;
        _credits = credits;
        _accounts = accounts;
    }

    public Task<Dictionary<string, (int group, int mat, int priv)>> GetActiveCreditsByClientAsync() =>
        _credits.GetActiveCreditsByClientAsync();

    public Task<int> GetCheckedInCountAsync(string clientId) => _activity.GetCheckedInCountAsync(clientId);
    public Task<Dictionary<string, int>> GetCheckedInCountsAsync() => _activity.GetCheckedInCountsAsync();
    public Task<Dictionary<string, DateTime>> GetLastVisitByClientAsync() => _activity.GetLastVisitByClientAsync();

    public async Task<IEnumerable<Client>> GetAllClientsAsync()
    {
        return await _clients.Find(c => !c.IsStudioRentalProfile).ToListAsync();
    }

    public async Task<Client?> GetClientByIdAsync(string id)
    {
        return await _clients.Find(c => c.Id == id).FirstOrDefaultAsync();
    }

    public async Task<IEnumerable<Client>> SearchClientsAsync(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return await GetAllClientsAsync();

        var digitsOnly = new string(query.Where(char.IsDigit).ToArray());

        var filterBuilder = Builders<Client>.Filter;
        var filter = filterBuilder.Or(
            filterBuilder.Regex(c => c.FullName, new MongoDB.Bson.BsonRegularExpression(query, "i")),
            filterBuilder.Regex(c => c.Email, new MongoDB.Bson.BsonRegularExpression(query, "i")),
            filterBuilder.Regex(c => c.PhoneNumber, new MongoDB.Bson.BsonRegularExpression(query, "i")),
            string.IsNullOrEmpty(digitsOnly)
                ? filterBuilder.Where(_ => false)
                : filterBuilder.Regex(c => c.PhoneNumber, new MongoDB.Bson.BsonRegularExpression(digitsOnly, "i"))
        );

        filter &= filterBuilder.Eq(c => c.IsStudioRentalProfile, false);
        return await _clients.Find(filter).ToListAsync();
    }

    public async Task<Client> CreateClientAsync(Client client)
    {
        await _clients.InsertOneAsync(client);

        if (!client.IsStudioRentalProfile)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _notifications.NotifyNewClientAsync(client);
                }
                catch { }
            });
        }

        return client;
    }

    public async Task SetEmailSubscribedAsync(string id, bool subscribed)
    {
        // Targeted single-field update — never a full ReplaceOne — so the client's
        // other state is untouched. "Subscribed" is the inverse of the opt-out flag.
        await _clients.UpdateOneAsync(
            c => c.Id == id,
            Builders<Client>.Update.Set(c => c.RetentionRemindersOptedOut, !subscribed));
    }

    public async Task UpdateClientAsync(string id, Client client)
    {
        var existing = await _clients.Find(c => c.Id == id).FirstOrDefaultAsync();

        client.Id = id;
        await _clients.ReplaceOneAsync(c => c.Id == id, client);

        if (existing is not null)
        {
            var changedBefore = new Dictionary<string, object?>();
            var changedAfter = new Dictionary<string, object?>();

            if (existing.FullName != client.FullName)
            {
                changedBefore["FullName"] = existing.FullName;
                changedAfter["FullName"] = client.FullName;
            }
            if (existing.Email != client.Email)
            {
                changedBefore["Email"] = existing.Email;
                changedAfter["Email"] = client.Email;

                // Keep the customer's LOGIN account email in sync with the CRM
                // email — otherwise editing a client's email here silently leaves
                // the customer logging in with the old address ("invalid login").
                await _accounts.SyncAccountEmailAsync(id, client.Email);
            }
            if (existing.PhoneNumber != client.PhoneNumber || existing.PhoneCountryCode != client.PhoneCountryCode)
            {
                changedBefore["Phone"] = $"{existing.PhoneCountryCode}{existing.PhoneNumber}";
                changedAfter["Phone"] = $"{client.PhoneCountryCode}{client.PhoneNumber}";
            }
            if (existing.DateOfBirth != client.DateOfBirth)
            {
                changedBefore["DateOfBirth"] = existing.DateOfBirth;
                changedAfter["DateOfBirth"] = client.DateOfBirth;
            }

            if (changedBefore.Count > 0)
            {
                await _audit.LogAsync(
                    action: "PII_UPDATE",
                    entityType: "Client",
                    entityId: id,
                    entityLabel: client.FullName,
                    before: changedBefore,
                    after: changedAfter);
            }
        }
    }

    public async Task<ClientNote?> AddNoteAsync(string clientId, string text, string? authorId, string? authorName)
    {
        var note = new ClientNote
        {
            Id = MongoDB.Bson.ObjectId.GenerateNewId().ToString(),
            Text = text,
            AuthorId = string.IsNullOrWhiteSpace(authorId) ? null : authorId,
            AuthorName = string.IsNullOrWhiteSpace(authorName) ? null : authorName,
            CreatedAt = DateTime.UtcNow,
        };

        // Targeted $push — never a full ReplaceOne — so appending a note can't
        // clobber any server-managed client state.
        var result = await _clients.UpdateOneAsync(
            c => c.Id == clientId,
            Builders<Client>.Update.Push(c => c.Notes, note));

        return result.MatchedCount == 0 ? null : note;
    }

    public async Task<NoteDeleteResult> DeleteNoteAsync(string clientId, string noteId, string? requesterId, bool isAdmin)
    {
        var client = await _clients.Find(c => c.Id == clientId).FirstOrDefaultAsync();
        if (client == null) return NoteDeleteResult.NotFound;

        var note = client.Notes?.FirstOrDefault(n => n.Id == noteId);
        if (note == null) return NoteDeleteResult.NotFound;

        var isAuthor = !string.IsNullOrEmpty(note.AuthorId)
            && !string.IsNullOrEmpty(requesterId)
            && note.AuthorId == requesterId;
        if (!isAuthor && !isAdmin) return NoteDeleteResult.Forbidden;

        // Targeted $pull by note id — leaves every other note and field intact.
        await _clients.UpdateOneAsync(
            c => c.Id == clientId,
            Builders<Client>.Update.PullFilter(c => c.Notes, n => n.Id == noteId));

        return NoteDeleteResult.Deleted;
    }

    public async Task<Client?> FindByPhoneOrEmailAsync(string phone, string? email)
    {
        if (!string.IsNullOrWhiteSpace(phone))
        {
            var byPhone = await _clients.Find(c => c.PhoneNumber == phone && !c.IsStudioRentalProfile).FirstOrDefaultAsync();
            if (byPhone != null) return byPhone;

            if (phone.StartsWith('+'))
            {
                var (cc, national) = PhoneSplitter.Split(phone);
                if (cc != null && !string.IsNullOrEmpty(national))
                {
                    byPhone = await _clients
                        .Find(c => c.PhoneCountryCode == cc && c.PhoneNumber == national && !c.IsStudioRentalProfile)
                        .FirstOrDefaultAsync();
                    if (byPhone != null) return byPhone;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(email))
        {
            return await _clients.Find(c => c.Email == email && !c.IsStudioRentalProfile).FirstOrDefaultAsync();
        }

        return null;
    }
}
