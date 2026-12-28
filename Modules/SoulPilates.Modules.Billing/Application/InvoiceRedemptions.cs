using MongoDB.Driver;
using SoulPilates.Modules.Billing.Contracts;

namespace SoulPilates.Modules.Billing.Application;

internal sealed class InvoiceRedemptions(IMongoDatabase db) : IInvoiceRedemptions
{
    private readonly IMongoCollection<Invoice> _invoices = db.GetCollection<Invoice>("Invoices");

    public Task LinkVoucherAsync(string invoiceId, string? redemptionId) =>
        _invoices.UpdateOneAsync(
            i => i.Id == invoiceId,
            Builders<Invoice>.Update.Set(i => i.VoucherRedemptionId, redemptionId));

    public Task LinkPromoAsync(string invoiceId, string? redemptionId) =>
        _invoices.UpdateOneAsync(
            i => i.Id == invoiceId,
            Builders<Invoice>.Update.Set(i => i.PromoRedemptionId, redemptionId));
}
