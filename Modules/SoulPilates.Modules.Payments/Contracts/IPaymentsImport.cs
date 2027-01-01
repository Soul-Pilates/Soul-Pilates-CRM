namespace SoulPilates.Modules.Payments.Contracts;

public interface IPaymentsImport
{
    Task InsertPaymentAsync(Payment item, CancellationToken ct);
}
