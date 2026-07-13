using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Core.Notifications;
using SoulPilates.Infrastructure.Data;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SoulPilates.Services;

public class ClientService : IClientService
{
    private readonly IMongoCollection<Client> _clients;
    private readonly IAuditLogger _audit;
    private readonly INotificationPublisher _notifications;

    public ClientService(MongoDbContext dbContext, IAuditLogger audit, INotificationPublisher notifications)
    {
        _clients = dbContext.GetCollection<Client>("Clients");
        _audit = audit;
        _notifications = notifications;
    }

    public async Task<IEnumerable<Client>> GetAllClientsAsync()
    {
        return await _clients.Find(_ => true).ToListAsync();
    }

    public async Task<Client?> GetClientByIdAsync(string id)
    {
        return await _clients.Find(c => c.Id == id).FirstOrDefaultAsync();
    }

    public async Task<IEnumerable<Client>> SearchClientsAsync(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return await GetAllClientsAsync();

        // P2-S13: phone may be queried as either the national portion ("0901…")
        // or the concatenated form ("+84901…"). Strip non-digits + leading '+'
        // from the query to derive a digit-only pattern that should match
        // either the country-code field, the national field, or the two
        // concatenated. We then OR a regex over each so the index isn't
        // strictly required (Mongo will fall back to a coll scan; the Clients
        // collection is small).
        var digitsOnly = new string(query.Where(char.IsDigit).ToArray());

        var filterBuilder = Builders<Client>.Filter;
        var filter = filterBuilder.Or(
            filterBuilder.Regex(c => c.FullName, new MongoDB.Bson.BsonRegularExpression(query, "i")),
            filterBuilder.Regex(c => c.Email, new MongoDB.Bson.BsonRegularExpression(query, "i")),
            filterBuilder.Regex(c => c.PhoneNumber, new MongoDB.Bson.BsonRegularExpression(query, "i")),
            // Match the digit-only form against PhoneNumber as well so a query
            // of "+84 901 234 567" still hits "901234567".
            string.IsNullOrEmpty(digitsOnly)
                ? filterBuilder.Where(_ => false)
                : filterBuilder.Regex(c => c.PhoneNumber, new MongoDB.Bson.BsonRegularExpression(digitsOnly, "i"))
        );

        return await _clients.Find(filter).ToListAsync();
    }

    public async Task<Client> CreateClientAsync(Client client)
    {
        await _clients.InsertOneAsync(client);

        // P5-PWA — NewClient ping to Admin + Manager users. Fire-and-forget
        // so a notification hiccup can't fail the client-add flow.
        _ = Task.Run(async () =>
        {
            try
            {
                var payload = new PushPayload
                {
                    Title = "🌱 New client added",
                    Body  = $"{client.FullName} · {client.PhoneCountryCode}{client.PhoneNumber}",
                    Icon  = "/icons/icon-192.png",
                    Badge = "/icons/icon-192.png",
                    Url   = $"/admin/clients/{client.Id}",
                    Tag   = $"newclient-{client.Id}",
                };
                await _notifications.PublishToRolesAsync(
                    new[] { "Admin", "Manager" },
                    NotificationCategory.NewClient,
                    payload);
            }
            catch { /* publisher logs internal failures */ }
        });

        return client;
    }

    public async Task UpdateClientAsync(string id, Client client)
    {
        // P4-S04 — audit PII edits only (FullName / PhoneNumber / Email /
        // DateOfBirth). Country code is paired with PhoneNumber so we treat
        // a change to either as a phone edit.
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

    /// <summary>
    /// Find a client by phone (split-aware) or email. Phone match strategy:
    /// <list type="number">
    ///   <item>Exact match on <c>PhoneNumber</c> (works for both legacy
    ///         concatenated rows and new national-only rows).</item>
    ///   <item>If the input looked concatenated (starts with <c>+</c>),
    ///         derive the (cc, national) split via
    ///         <see cref="PhoneSplitter"/> and try matching <c>cc</c> +
    ///         <c>national</c> on the entity's two fields.</item>
    /// </list>
    /// </summary>
    public async Task<Client?> FindByPhoneOrEmailAsync(string phone, string? email)
    {
        if (!string.IsNullOrWhiteSpace(phone))
        {
            // Direct equality first — handles split-form input ("901234567")
            // and legacy concat-form rows.
            var byPhone = await _clients.Find(c => c.PhoneNumber == phone).FirstOrDefaultAsync();
            if (byPhone != null) return byPhone;

            // Try splitting and matching the (cc, national) pair against the
            // two-field representation.
            if (phone.StartsWith('+'))
            {
                var (cc, national) = PhoneSplitter.Split(phone);
                if (cc != null && !string.IsNullOrEmpty(national))
                {
                    byPhone = await _clients
                        .Find(c => c.PhoneCountryCode == cc && c.PhoneNumber == national)
                        .FirstOrDefaultAsync();
                    if (byPhone != null) return byPhone;
                }
            }
        }

        // Fallback: match by email
        if (!string.IsNullOrWhiteSpace(email))
        {
            return await _clients.Find(c => c.Email == email).FirstOrDefaultAsync();
        }

        return null;
    }
}

