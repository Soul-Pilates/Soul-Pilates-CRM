using MongoDB.Driver;
using SoulPilates.Modules.Payments.Contracts;

namespace SoulPilates.Modules.Payments.Application;

internal sealed class CollectedPayments(IMongoDatabase db) : ICollectedPayments
{
    public Task<List<Payment>> ListAsync(List<string> invoiceIds, DateTime start, DateTime end) =>
        db.GetCollection<Payment>("Payments")
            .Find(p => invoiceIds.Contains(p.InvoiceId) && p.PaymentDate >= start && p.PaymentDate <= end)
            .ToListAsync();
}
