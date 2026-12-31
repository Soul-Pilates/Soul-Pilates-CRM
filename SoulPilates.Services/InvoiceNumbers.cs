using System.Globalization;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

// InvoiceCounters holds both daily high-water marks and QR reservations. Neither
// expires: issued numbers and transfer instructions must never be recycled.
internal sealed class InvoiceNumbers(MongoDbContext db)
{
    private readonly IMongoCollection<Invoice> invoices = db.GetCollection<Invoice>("Invoices");
    private readonly IMongoCollection<PayOsAttempt> orders = db.GetCollection<PayOsAttempt>("PayOsAttempts");
    private readonly IMongoCollection<BsonDocument> counters = db.GetCollection<BsonDocument>("InvoiceCounters");
    private static FilterDefinition<BsonDocument> Key(string id) => Builders<BsonDocument>.Filter.Eq("_id", id);

    public static void EnsureIndex(IMongoCollection<Invoice> collection)
    {
        var f = Builders<Invoice>.Filter;
        collection.Indexes.CreateOne(new CreateIndexModel<Invoice>(
            Builders<Invoice>.IndexKeys.Ascending(i => i.InvoiceNumber),
            new CreateIndexOptions<Invoice> {
                Name = "ux_studio_invoice_number", Unique = true,
                PartialFilterExpression = f.Gte(i => i.InvoiceNumber, "SP-INV-") & f.Lt(i => i.InvoiceNumber, "SP-INV.")
            }));
    }

    private async Task<int> IncrementAsync(string id)
    {
        var row = await counters.FindOneAndUpdateAsync(Key(id), Builders<BsonDocument>.Update.Inc("Sequence", 1),
            new FindOneAndUpdateOptions<BsonDocument> { ReturnDocument = ReturnDocument.After });
        return row["Sequence"].AsInt32;
    }

    public async Task<string> NextAsync(DateTime utc)
    {
        var prefix = "SP-INV-" + StudioTime.Local(utc).ToString("yyMMdd", CultureInfo.InvariantCulture) + "-";
        if (!await counters.Find(Key(prefix)).AnyAsync())
        {
            var last = await invoices.Find(Builders<Invoice>.Filter.Regex(i => i.InvoiceNumber,
                    new BsonRegularExpression("^" + prefix + "[0-9]{4}$")))
                .SortByDescending(i => i.InvoiceNumber).Project(i => i.InvoiceNumber).FirstOrDefaultAsync();
            var seed = last == null ? 0 : int.Parse(last[^4..], CultureInfo.InvariantCulture);
            await counters.UpdateOneAsync(Key(prefix), Builders<BsonDocument>.Update.SetOnInsert("Sequence", seed),
                new UpdateOptions { IsUpsert = true });
        }
        while (true)
        {
            var sequence = await IncrementAsync(prefix);
            if (sequence > 9999) throw new InvalidOperationException("INVOICE.DAILY_LIMIT");
            var number = prefix + sequence.ToString("D4", CultureInfo.InvariantCulture);
            if (!await invoices.Find(i => i.InvoiceNumber == number).AnyAsync()) return number;
        }
    }

    public async Task<string?> ReservedAsync(string invoiceId)
    {
        var row = await counters.Find(Key("qr:" + invoiceId)).FirstOrDefaultAsync();
        return row?["Number"].AsString;
    }

    // Caller holds the checkout scope lock. Re-opening an active QR never reaches here.
    public async Task AssignAsync(PayOsAttempt order)
    {
        string? number = null;
        if (order.Purpose == "BALANCE")
        {
            number = await invoices.Find(i => i.Id == order.InvoiceId).Project(i => i.InvoiceNumber).FirstAsync();
            // Imported invoices may not have a studio number. Keep their independent random code.
            if (number == null || !Regex.IsMatch(number, @"\ASP-INV-[1-9][0-9]{5}-[0-9]{4}\z")) return;
        }
        else
        {
            var prior = await orders.Find(o => o.Scope == order.Scope && o.Provider == "SEPAY" && o.ClientId == order.ClientId)
                .SortByDescending(o => o.CreatedAt).ThenByDescending(o => o.OrderCode).FirstOrDefaultAsync();
            if (prior?.Status is "CANCELLED" or "EXPIRED" && !await invoices.Find(i => i.Id == prior.InvoiceId).AnyAsync())
            {
                number = await ReservedAsync(prior.InvoiceId);
                if (number != null) order.InvoiceId = prior.InvoiceId;
            }
            number ??= await NextAsync(order.CreatedAt);
        }
        var key = "qr:" + order.InvoiceId;
        if (!await counters.Find(Key(key)).AnyAsync())
        {
            var priorCount = await orders.CountDocumentsAsync(o => o.InvoiceId == order.InvoiceId && o.Provider == "SEPAY");
            await counters.UpdateOneAsync(Key(key), Builders<BsonDocument>.Update
                .SetOnInsert("Number", number).SetOnInsert("Sequence", checked((int)priorCount)),
                new UpdateOptions { IsUpsert = true });
        }
        var stem = long.Parse(number.Substring(7, 6) + number[^4..], CultureInfo.InvariantCulture);
        // Historic random order codes and cash holds share the same numeric _id.
        do
        {
            var attempt = await IncrementAsync(key);
            if (attempt > 999) throw new InvalidOperationException("PAYMENT.QR_LIMIT");
            order.OrderCode = stem * 1000 + attempt;
        } while (await orders.Find(o => o.OrderCode == order.OrderCode).AnyAsync());
    }
}
