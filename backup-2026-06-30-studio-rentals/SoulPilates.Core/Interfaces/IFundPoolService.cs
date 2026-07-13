using SoulPilates.Core.DTOs;

namespace SoulPilates.Core.Interfaces;

/// <summary>
/// Service for querying the Marketing and Savings reserve pool balances.
/// Balances are ledger-derived: Σ(washout allocations) − Σ(pool-tagged expenses).
/// No mutable "balance" field — the service re-derives from source-of-truth
/// collections on every call, ensuring consistency with the accounting pipeline.
/// </summary>
public interface IFundPoolService
{
    /// <summary>
    /// Returns the current balance for each pool by summing all computed
    /// <see cref="Entities.MonthlyWashout"/> allocations (credits) and all
    /// <see cref="Entities.Expense"/> rows tagged with the pool's FundSource (debits).
    /// </summary>
    Task<FundPoolSummary> GetPoolBalancesAsync(CancellationToken ct = default);

    /// <summary>
    /// Returns the month-by-month ledger for a specific pool, showing
    /// each credit (washout allocation) and debit (expense) in chronological
    /// order with running balances. Used by the Fund Accounts detail view.
    /// </summary>
    /// <param name="poolType"><c>"MARKETING"</c> or <c>"SAVINGS"</c>.</param>
    Task<FundPoolLedger> GetPoolLedgerAsync(string poolType, CancellationToken ct = default);
}
