using MongoDB.Driver;
using SoulPilates.Modules.Billing.Contracts;

namespace SoulPilates.Modules.Billing.Application;

internal sealed class BillingImport(IMongoDatabase db) : IBillingImport
{
    private readonly IMongoCollection<Invoice> _invoices = db.GetCollection<Invoice>("Invoices");

    public Task InsertInvoiceAsync(Invoice item, CancellationToken ct) =>
        _invoices.InsertOneAsync(item, cancellationToken: ct);

    public Task ReplaceInvoiceAsync(Invoice item, CancellationToken ct) =>
        _invoices.ReplaceOneAsync(x => x.Id == item.Id, item, cancellationToken: ct);

    public Task<List<Invoice>> ListMerchSalesAsync(CancellationToken ct) =>
        _invoices.Find(i => i.InvoiceNumber.Contains("MERCH")).ToListAsync(ct);

    public Task<List<Invoice>> IssuedBetweenAsync(DateTime start, DateTime end, CancellationToken ct) =>
        _invoices.Find(i => i.IssueDate >= start && i.IssueDate <= end).ToListAsync(ct);
}
