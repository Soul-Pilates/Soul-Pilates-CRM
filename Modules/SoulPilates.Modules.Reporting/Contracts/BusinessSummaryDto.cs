namespace SoulPilates.Modules.Reporting.Contracts;

/// <summary>
/// Compact business snapshot for the dashboard "Business Summary" widget,
/// computed for an arbitrary date window (Today / This Week / This Month).
/// Profit is Revenue − Expenses − Commissions.
/// </summary>
public class BusinessSummaryDto
{
    public decimal RevenueVnd { get; set; }
    public decimal ExpensesVnd { get; set; }
    public decimal CommissionsVnd { get; set; }
    public decimal ProfitVnd { get; set; }
    public int NewClients { get; set; }
    public int ClassesHeld { get; set; }
    public int PackagesSold { get; set; }
    public int Bookings { get; set; }
}
