namespace SoulPilates.Modules.Accounting.Contracts;

/// <summary>One staff member's salary for a given month (Monthly Salaries editor).</summary>
public class MonthlySalaryRow
{
    public string StaffId { get; set; } = "";
    public string StaffName { get; set; } = "";
    public string Role { get; set; } = "";
    public decimal Amount { get; set; }
}
