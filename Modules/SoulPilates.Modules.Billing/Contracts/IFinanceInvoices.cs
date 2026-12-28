namespace SoulPilates.Modules.Billing.Contracts;

public interface IFinanceInvoices
{
    Task<List<Invoice>> NonVoidedAsync(DateTime start, DateTime end);
    Task<List<Invoice>> PaidMonthAsync(DateTime start, DateTime nextMonth, CancellationToken ct);
    Task<decimal> NetPaidRevenueAsync(DateTime start, DateTime end);
}
