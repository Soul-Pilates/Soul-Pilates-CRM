namespace SoulPilates.Modules.Billing.Contracts;

public interface IInvoiceBookings
{
    Task<bool> IsOnlineDepositAsync(string attendanceId, string clientId);
    Task<bool> RequiresOnlineCheckoutAsync(List<string> ids, bool includeReserved);
    Task SyncPaymentAsync(string attendanceId, decimal paid, decimal due);
}
