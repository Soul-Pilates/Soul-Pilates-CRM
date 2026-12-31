using MongoDB.Driver;
using MongoDB.Bson;
using System.Globalization;
using System.Text.RegularExpressions;
using SoulPilates.Modules.Payments.Contracts;

namespace SoulPilates.Modules.Payments.Application;

internal sealed class InvoicePayments(IMongoDatabase db, IFinanceInvoices invoices) : IInvoicePayments
{
    private readonly IMongoCollection<Payment> _payments = db.GetCollection<Payment>("Payments");

    private IMongoCollection<PayOsAttempt> OnlineOrders => db.GetCollection<PayOsAttempt>("PayOsAttempts");
    private IMongoCollection<BsonDocument> SePayEvents => db.GetCollection<BsonDocument>("SePayEvents");

    public async Task<List<string>> FindSePayInvoicesAsync(string term)
    {
        var refs = await SePayEvents.Find(Builders<BsonDocument>.Filter.Eq("Success", true) &
                Builders<BsonDocument>.Filter.Regex("ReferenceCode", new BsonRegularExpression("^" + Regex.Escape(term) + "$", "i")))
            .Project(Builders<BsonDocument>.Projection.Include("OrderCode")).ToListAsync();
        var codes = refs.Select(x => x["OrderCode"].AsInt64).ToList();
        var upper = term.ToUpperInvariant();
        var f = Builders<PayOsAttempt>.Filter;
        var match = f.In(o => o.OrderCode, codes);
        var isCode = Regex.IsMatch(upper, @"\A[A-Z]{2,6}[0-9]{13}\z");
        if (isCode)
            match |= f.Eq(o => o.OrderCode, long.Parse(upper[^13..], CultureInfo.InvariantCulture)) &
                f.Eq("Qr.Description", upper);
        if (codes.Count == 0 && !isCode) return [];
        return await OnlineOrders.Find(f.Eq(o => o.Provider, "SEPAY") & match).Project(o => o.InvoiceId).ToListAsync();
    }

    public async Task<Dictionary<string, InvoiceTransfer>> TransfersAsync(string id)
    {
        var transfers = (await OnlineOrders.Find(o => o.InvoiceId == id && o.Provider == "SEPAY" && o.Status == "PAID")
            .ToListAsync()).ToDictionary(o => o.PaymentId);
        var eventIds = transfers.Values.Select(o => o.Reference).OfType<string>().ToArray();
        var references = (await SePayEvents.Find(Builders<BsonDocument>.Filter.In("_id", eventIds)).ToListAsync())
            .ToDictionary(e => e["_id"].AsString, e => e.GetValue("ReferenceCode", "").AsString);

        return transfers.ToDictionary(x => x.Key, x => new InvoiceTransfer(x.Value.Qr?.Description,
            x.Value.Purpose, references.GetValueOrDefault(x.Value.Reference ?? "")));
    }

    public async Task<string> NumberAsync(Invoice invoice)
    {
        var numbers = new InvoiceNumbers(db, invoices);
        var reserved = invoice.PaymentMethod == "SEPAY" && invoice.Id != null
            ? await numbers.ReservedAsync(invoice.Id) : null;
        return reserved ?? await numbers.NextAsync(invoice.IssueDate);
    }

    public Task UpdateMethodAsync(string paymentId, string newMethod) =>
        _payments.UpdateOneAsync(p => p.Id == paymentId, Builders<Payment>.Update.Set(p => p.PaymentMethod, newMethod));

    public async Task<IAsyncDisposable> TakeAsync(string scope) => await PaymentLock.TakeAsync(db, scope);
    public Task EnsureMovableAsync(string attendanceId) => PaymentLock.EnsureMovableAsync(db, attendanceId);

    public Task<List<Payment>> ListAsync(string invoiceId, bool chronological = false)
    {
        var query = _payments.Find(p => p.InvoiceId == invoiceId);
        return chronological ? query.SortBy(p => p.PaymentDate).ToListAsync() : query.ToListAsync();
    }

    public Task<List<Payment>> ListAsync(IEnumerable<string> invoiceIds) =>
        _payments.Find(Builders<Payment>.Filter.In(p => p.InvoiceId, invoiceIds)).ToListAsync();

    public Task InsertAsync(Payment payment) => _payments.InsertOneAsync(payment);

    public async Task<long> DeleteAsync(string invoiceId) =>
        (await _payments.DeleteManyAsync(p => p.InvoiceId == invoiceId)).DeletedCount;

    public async Task<Dictionary<string, decimal>> TotalsAsync(List<string> invoiceIds) =>
        (await _payments.Find(p => invoiceIds.Contains(p.InvoiceId))
            .Project(p => new { p.InvoiceId, p.AmountPaid }).ToListAsync())
            .GroupBy(p => p.InvoiceId).ToDictionary(g => g.Key, g => g.Sum(p => p.AmountPaid));
}
