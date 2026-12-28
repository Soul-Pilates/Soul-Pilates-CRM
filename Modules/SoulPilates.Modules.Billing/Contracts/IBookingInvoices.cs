namespace SoulPilates.Modules.Billing.Contracts;

public interface IBookingInvoices
{
    Task<List<Invoice>> ListAsync(List<string> attendanceIds);
    Task<Invoice?> FindAsync(string attendanceId);
    Task<Invoice?> FindRentalAsync(string? invoiceId, string? sessionId);
    Task InsertAsync(Invoice invoice);
    Task ReplaceAsync(Invoice invoice);
    Task MarkPaidAsync(string invoiceId);
    Task MoveAsync(string attendanceId, string replacementId, string sessionId);
    Task<decimal> PaidAsync(string invoiceId);
}
