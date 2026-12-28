namespace SoulPilates.Modules.Billing.Contracts;

public interface IInvoiceReferrals
{
    Task UpsertAsync(Invoice invoice);
}

public interface IReceiptRenderer
{
    byte[] Render(InvoiceReceiptModel model);
}

public interface IReceiptEmail
{
    Task SendReceiptAsync(string toEmail, string clientName, InvoiceReceiptModel receipt, byte[] pdfBytes);
}
