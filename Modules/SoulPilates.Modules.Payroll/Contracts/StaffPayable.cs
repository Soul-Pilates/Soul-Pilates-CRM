using SoulPilates.SharedKernel;
namespace SoulPilates.Modules.Payroll.Contracts;

/// <summary>
/// Per-staff per-month payable record for non-owner staff (Nhi, Phong, Linna).
/// Mirrors <see cref="OwnerDistribution"/>: Salary + Reimbursement + Commission +
/// Bonus = TotalPayable. Each component is populated by a dedicated slice:
/// <list type="bullet">
///   <item><c>ReimbursementAmount</c> — P2-S05 (this slice)</item>
///   <item><c>BonusAmount</c> — P2-S06</item>
///   <item><c>SalaryAmount</c> — P2-S09 (after payroll consolidation)</item>
///   <item><c>CommissionAmount</c> — P2-S10 (referee commissions, when staff = referee)</item>
/// </list>
/// <para>
/// Owner-named staff don't get a <c>StaffPayable</c> row — their reimbursements
/// flow through <see cref="OwnerDistribution.ReimbursementAmount"/> instead.
/// </para>
/// </summary>
public class StaffPayable : BaseEntity
{
    /// <summary>Canonical (trimmed; preserve original case for display) staff name.</summary>
    public string StaffName { get; set; } = null!;

    public int Year { get; set; }
    public int Month { get; set; }

    public decimal SalaryAmount { get; set; }       // P2-S09
    public decimal ReimbursementAmount { get; set; } // P2-S05
    public decimal CommissionAmount { get; set; }    // P2-S10
    public decimal BonusAmount { get; set; }         // P2-S06
    public decimal ReceptionistAttendanceCommissionAmount { get; set; }
    public decimal ReceptionistKpiBonusAmount { get; set; }

    /// <summary>
    /// This staff member's achieved amount from the new per-staff KPI system
    /// (<c>StaffKpiConfig</c> — Reception from Jan 2027, Instructor from Dec 2026).
    /// Tracked separately from <see cref="ReceptionistKpiBonusAmount"/> (the legacy
    /// studio-wide reception bonus) so recomputing one never clobbers the other.
    /// </summary>
    public decimal StaffKpiBonusAmount { get; set; }

    public decimal TotalPayable { get; set; }

    public string PaidStatus { get; set; } = "PENDING"; // "PENDING" | "PAID" | "PARTIAL"
    public DateTime? PaidAt { get; set; }
}
