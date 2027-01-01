namespace SoulPilates.Modules.Reporting.Contracts;

/// <summary>
/// One business day's cash picture: the live system-computed cash total plus
/// whatever reconciliation (if any) an admin already submitted for that day.
/// </summary>
public class CashReconciliationDayDto
{
    public DateTime Date { get; set; }

    /// <summary>Always live-computed from real Payment rows, never stale.</summary>
    public decimal SystemCashAmountVnd { get; set; }

    public bool IsReconciled { get; set; }
    public decimal? CountedCashAmountVnd { get; set; }
    public decimal? VarianceVnd { get; set; }
    public string? Note { get; set; }
    public string? ReconciledByName { get; set; }
    public DateTime? ReconciledAt { get; set; }

    /// <summary>
    /// The system cash total AT THE TIME of reconciliation (may differ from
    /// the live SystemCashAmountVnd above if a payment for that day was
    /// corrected/added after the reconciliation was submitted).
    /// </summary>
    public decimal? SystemCashAmountAtReconciliationVnd { get; set; }
}

public class SubmitCashReconciliationRequest
{
    public DateTime Date { get; set; }
    public decimal CountedCashAmountVnd { get; set; }
    public string? Note { get; set; }
}
