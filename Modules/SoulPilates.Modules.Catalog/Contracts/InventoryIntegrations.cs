namespace SoulPilates.Modules.Catalog.Contracts;

public interface ISkuInvoiceQuery
{
    Task<bool> IsReferencedAsync(string skuId);
}

public interface ILowStockNotifier
{
    Task NotifyAsync(string skuId, MerchandiseSku updated);
}
