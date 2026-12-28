namespace SoulPilates.Modules.Accounting.Contracts;

/// <summary>
/// Wire DTO for the dashboard's Investment Payback widget (P2-S12).
///
/// <para>
/// All amounts in VND. Computed values follow the studio's existing sheet
/// conventions:
/// </para>
/// <list type="bullet">
///   <item><c>InvestmentRemainingVnd = InitialInvestmentVnd − CumulativeNetProfitVnd</c>
///         (negative when the business has earned more than it cost to launch).</item>
///   <item><c>PaybackPercentage = CumulativeNetProfitVnd / InitialInvestmentVnd × 100</c>,
///         expressed 0–100+ as a raw percentage. The widget clamps to 100 for
///         display; the DTO returns the raw value so a future "over-recovered"
///         badge can show the actual figure.</item>
/// </list>
/// </summary>
public class PaybackSummaryDto
{
    /// <summary>Sum of <c>CapitalInvestment.PurchaseAmount</c> where <c>IsPreOpening=true</c>.</summary>
    public decimal InitialInvestmentVnd { get; set; }

    /// <summary>Sum of <c>CapitalInvestment.PurchaseAmount</c> where <c>IsPreOpening=false</c>.</summary>
    public decimal PostOpeningCapExVnd { get; set; }

    /// <summary>Sum of <c>MonthlyWashout.NetIncome</c> for every washout row up to and including the present month.</summary>
    public decimal CumulativeNetProfitVnd { get; set; }

    /// <summary><c>InitialInvestmentVnd − CumulativeNetProfitVnd</c>. Negative when over-recovered.</summary>
    public decimal InvestmentRemainingVnd { get; set; }

    /// <summary>
    /// <c>CumulativeNetProfitVnd / InitialInvestmentVnd × 100</c>, raw (uncapped).
    /// Returns <c>0</c> when <c>InitialInvestmentVnd</c> is zero (avoids divide-by-zero
    /// on a fresh DB without having to special-case it on the client).
    /// </summary>
    public decimal PaybackPercentage { get; set; }

    /// <summary>Wall-clock at compute time (server's UtcNow). Surfaces "as of …" in the widget tooltip.</summary>
    public DateTime ComputedAt { get; set; }
}
