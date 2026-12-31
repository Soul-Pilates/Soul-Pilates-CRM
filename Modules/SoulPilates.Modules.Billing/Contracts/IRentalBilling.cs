namespace SoulPilates.Modules.Billing.Contracts;

public sealed record RentalInvoice(string Id, string InvoiceNumber, string Status, decimal TotalNet);

public interface IRentalBilling
{
    Task<Dictionary<string, string>> GetLineProductsAsync(List<string> clientIds, List<string> lineIds);
    Task<Dictionary<string, RentalInvoice>> GetInvoicesAsync(List<string> ids);
    Task<Dictionary<string, decimal>> GetPaymentsAsync(List<string> invoiceIds);
}
