using MongoDB.Driver;
using SoulPilates.Modules.Billing.Contracts;

namespace SoulPilates.Modules.Billing.Application;

internal sealed class FinanceInvoices(IMongoDatabase db) : IFinanceInvoices
{
    private readonly IMongoCollection<Invoice> _invoices = db.GetCollection<Invoice>("Invoices");

    public Task<List<Invoice>> NonVoidedAsync(DateTime start, DateTime end) =>
        _invoices.Find(i => i.IssueDate >= start && i.IssueDate <= end && i.Status != "VOIDED").ToListAsync();

    public Task<List<Invoice>> PaidMonthAsync(DateTime start, DateTime nextMonth, CancellationToken ct) =>
        _invoices.Find(i => i.Status == "PAID" && i.IssueDate >= start && i.IssueDate < nextMonth).ToListAsync(ct);

    public async Task<decimal> NetPaidRevenueAsync(DateTime start, DateTime end) =>
        (await _invoices.Find(i => i.IssueDate >= start && i.IssueDate <= end && i.Status == "PAID")
            .ToListAsync()).Sum(i => i.TotalNet - i.OnlineFeeAmount);

    public async Task<string?> LatestStudioNumberAsync(string prefix) =>
        await _invoices.Find(Builders<Invoice>.Filter.Regex(i => i.InvoiceNumber,
            new MongoDB.Bson.BsonRegularExpression("^" + System.Text.RegularExpressions.Regex.Escape(prefix) + "[0-9]{4}$")))
            .SortByDescending(i => i.InvoiceNumber).Project(i => i.InvoiceNumber).FirstOrDefaultAsync();

    public Task<bool> NumberExistsAsync(string number) =>
        _invoices.Find(i => i.InvoiceNumber == number).AnyAsync();

    public Task<bool> InvoiceExistsAsync(string id) => _invoices.Find(i => i.Id == id).AnyAsync();

    public Task<string> GetNumberAsync(string id) =>
        _invoices.Find(i => i.Id == id).Project(i => i.InvoiceNumber).FirstAsync();
}
