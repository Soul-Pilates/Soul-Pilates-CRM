namespace SoulPilates.Modules.Accounting.Contracts;

public interface IAccountingImport
{
    Task InsertExpenseAsync(Expense item, CancellationToken ct);
    Task InsertOwnerLoanAsync(OwnerLoan item, CancellationToken ct);
    Task InsertOwnerProfileAsync(OwnerProfile item, CancellationToken ct);
    Task InsertOwnerDistributionAsync(OwnerDistribution item, CancellationToken ct);
    Task InsertMonthlyWashoutAsync(MonthlyWashout item, CancellationToken ct);
    Task<List<OwnerProfile>> ActiveOwnersAsync(CancellationToken ct);
    Task<bool> HasOwnerAsync(string staffId, CancellationToken ct);
    Task<bool> HasLoansAsync(CancellationToken ct);
    Task<List<Expense>> ExpensesBetweenAsync(DateTime start, DateTime end, CancellationToken ct);
    Task<MonthlyWashout?> FindWashoutAsync(int year, int month, CancellationToken ct);
    Task<OwnerDistribution?> FindDistributionAsync(string staffId, int year, int month, CancellationToken ct);
    Task ReplaceOwnerDistributionAsync(OwnerDistribution item, CancellationToken ct);
    Task ReplaceMonthlyWashoutAsync(MonthlyWashout item, CancellationToken ct);
    Task<long> RenamePayablesAsync(string pattern, string name, bool commit, CancellationToken ct);
}
