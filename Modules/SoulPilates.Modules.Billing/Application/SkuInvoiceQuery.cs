using MongoDB.Driver;
using SoulPilates.Modules.Billing.Contracts;

namespace SoulPilates.Modules.Billing.Application;

internal sealed class SkuInvoiceQuery(IMongoDatabase db) : ISkuInvoiceQuery
{
    public Task<bool> IsReferencedAsync(string skuId) =>
        db.GetCollection<Invoice>("Invoices").Find(i => i.Lines.Any(l => l.VariantId == skuId)).AnyAsync();
}
