using SoulPilates.SharedKernel;
namespace SoulPilates.Modules.Accounting.Contracts;

/// <summary>
/// Audit-trail row for a reimbursement-settle action. Records which expense
/// rows were folded into which (Year, Month) for which staff member, by whom,
/// and when. Inserted by <c>AccountingService.SettleReimbursementsAsync</c>.
/// <para>
/// We keep the ExpenseIds embedded so the audit trail is self-contained — no
/// joins required to reconstruct what was settled. Useful when an expense is
/// later edited (the batch still shows what was settled at the time).
/// </para>
/// </summary>
public class ReimbursementSettleBatch : BaseEntity
{
    public string StaffName { get; set; } = null!;
    public int Year { get; set; }
    public int Month { get; set; }
    public List<string> ExpenseIds { get; set; } = new();
    public decimal TotalAmount { get; set; }
    public string SettledByUserId { get; set; } = null!;
    public DateTime SettledAt { get; set; } = DateTime.UtcNow;
}
