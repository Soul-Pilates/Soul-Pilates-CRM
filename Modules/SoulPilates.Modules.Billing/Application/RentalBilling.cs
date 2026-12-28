using MongoDB.Driver;
using SoulPilates.Modules.Billing.Contracts;

namespace SoulPilates.Modules.Billing.Application;

internal sealed class RentalBilling(IMongoDatabase db) : IRentalBilling
{
    private readonly IMongoCollection<Invoice> _invoices = db.GetCollection<Invoice>("Invoices");
    private readonly IMongoCollection<Payment> _payments = db.GetCollection<Payment>("Payments");

    public async Task<Dictionary<string, string>> GetLineProductsAsync(List<string> clientIds, List<string> lineIds) =>
        (await _invoices.Find(i => clientIds.Contains(i.ClientId)).Project(i => i.Lines).ToListAsync())
            .SelectMany(lines => lines)
            .Where(l => !string.IsNullOrWhiteSpace(l.Id) && lineIds.Contains(l.Id))
            .GroupBy(l => l.Id!).ToDictionary(g => g.Key, g => g.First().ProductId);

    public async Task<Dictionary<string, RentalInvoice>> GetInvoicesAsync(List<string> ids) =>
        (await _invoices.Find(i => ids.Contains(i.Id!))
            .Project(i => new RentalInvoice(i.Id!, i.InvoiceNumber, i.Status, i.TotalNet)).ToListAsync())
            .ToDictionary(i => i.Id);

    public async Task<Dictionary<string, decimal>> GetPaymentsAsync(List<string> invoiceIds) =>
        (await _payments.Find(p => invoiceIds.Contains(p.InvoiceId))
            .Project(p => new { p.InvoiceId, p.AmountPaid }).ToListAsync())
            .GroupBy(p => p.InvoiceId).ToDictionary(g => g.Key, g => g.Sum(p => p.AmountPaid));
}
