namespace SoulPilates.Modules.Billing.Contracts;

public interface IBillingImport
{
    Task InsertInvoiceAsync(Invoice item, CancellationToken ct);
    Task ReplaceInvoiceAsync(Invoice item, CancellationToken ct);
    Task<List<Invoice>> ListMerchSalesAsync(CancellationToken ct);
    Task<List<Invoice>> IssuedBetweenAsync(DateTime start, DateTime end, CancellationToken ct);
}
