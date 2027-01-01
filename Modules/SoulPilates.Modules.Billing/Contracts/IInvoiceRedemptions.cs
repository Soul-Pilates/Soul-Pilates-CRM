namespace SoulPilates.Modules.Billing.Contracts;

public interface IInvoiceRedemptions
{
    Task LinkVoucherAsync(string invoiceId, string? redemptionId);
    Task LinkPromoAsync(string invoiceId, string? redemptionId);
}
