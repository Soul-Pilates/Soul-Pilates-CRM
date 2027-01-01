namespace SoulPilates.Modules.Billing.Contracts;

public interface ICashBalanceUndo
{
    Task UndoCashBalanceAsync(string invoiceId, string paymentId, string actorId, string reason);
}

public sealed record InvoiceTransfer(string? Code, string? Purpose, string? BankReference);

public interface IInvoicePayments
{
    Task<string> NumberAsync(Invoice invoice);
    Task UpdateMethodAsync(string paymentId, string newMethod);
    Task<List<string>> FindSePayInvoicesAsync(string term);
    Task<Dictionary<string, InvoiceTransfer>> TransfersAsync(string id);
    Task<IAsyncDisposable> TakeAsync(string scope);
    Task EnsureMovableAsync(string attendanceId);
    Task<List<Payment>> ListAsync(string invoiceId, bool chronological = false);
    Task<List<Payment>> ListAsync(IEnumerable<string> invoiceIds);
    Task<Dictionary<string, decimal>> TotalsAsync(List<string> invoiceIds);
    Task InsertAsync(Payment payment);
    Task<long> DeleteAsync(string invoiceId);
}
