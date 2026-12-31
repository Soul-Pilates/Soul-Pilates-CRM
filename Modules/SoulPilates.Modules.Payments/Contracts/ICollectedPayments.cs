namespace SoulPilates.Modules.Payments.Contracts;

public interface ICollectedPayments
{
    Task<List<Payment>> ListAsync(List<string> invoiceIds, DateTime start, DateTime end);
}
