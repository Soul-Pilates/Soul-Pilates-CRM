namespace SoulPilates.Modules.Accounting.Contracts;

public interface IReimbursementNotifier
{
    Task NotifyAsync(ReimbursementSettleBatch batch, string? userId, int year, int month);
}
