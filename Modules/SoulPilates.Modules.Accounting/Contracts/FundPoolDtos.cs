namespace SoulPilates.Modules.Accounting.Contracts;

/// <summary>
/// Aggregated balance summary for the Marketing and Savings reserve pools.
/// Returned by <see cref="Interfaces.IFundPoolService.GetPoolBalancesAsync"/>.
/// Balances are ledger-derived: Σ(washout allocations) − Σ(pool-tagged expenses).
/// </summary>
public class FundPoolSummary
{
    public PoolBalance Marketing { get; set; } = new();
    public PoolBalance Savings { get; set; } = new();
}

/// <summary>Balance breakdown for a single reserve pool.</summary>
public class PoolBalance
{
    /// <summary>Sum of all <c>MonthlyWashout.*Allocation</c> across computed months.</summary>
    public decimal TotalAllocated { get; set; }

    /// <summary>Sum of all <c>Expense</c> rows tagged with this pool's <c>FundSource</c>.</summary>
    public decimal TotalSpent { get; set; }

    /// <summary><c>TotalAllocated − TotalSpent</c>. Negative means the pool is overdrawn.</summary>
    public decimal Balance { get; set; }

    /// <summary>True when <see cref="Balance"/> is negative — signals UI to show a warning.</summary>
    public bool IsOverdrawn { get; set; }
}

/// <summary>
/// Month-by-month ledger for a single reserve pool, showing each allocation
/// credit and expense debit in chronological order. Returned by
/// <see cref="Interfaces.IFundPoolService.GetPoolLedgerAsync"/>.
/// </summary>
public class FundPoolLedger
{
    public string PoolType { get; set; } = null!;
    public List<LedgerEntry> Entries { get; set; } = new();
    public decimal RunningBalance { get; set; }
}

/// <summary>A single credit or debit line in a pool ledger.</summary>
public class LedgerEntry
{
    /// <summary><c>"ALLOCATION"</c> (credit from washout) or <c>"EXPENSE"</c> (debit).</summary>
    public string Type { get; set; } = null!;

    public int Year { get; set; }
    public int Month { get; set; }

    /// <summary>Positive for allocations, positive for expenses (the sign is implied by <see cref="Type"/>).</summary>
    public decimal Amount { get; set; }

    /// <summary>Washout label (e.g. "2026-03 allocation") or expense description.</summary>
    public string? Description { get; set; }

    /// <summary>The <c>Expense.Id</c> for debit entries; null for allocation entries.</summary>
    public string? ExpenseId { get; set; }

    /// <summary>The category of the expense (for debit entries only).</summary>
    public string? Category { get; set; }

    /// <summary>Date of the allocation (washout CalculatedAt) or expense (DateIncurred).</summary>
    public DateTime Date { get; set; }

    /// <summary>Running balance after this entry (computed at query time).</summary>
    public decimal RunningBalanceAfter { get; set; }
}
