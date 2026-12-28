namespace SoulPilates.Modules.Payroll.Contracts;

public interface ISalaryExpenses
{
    Task<decimal> TotalAsync(string staffId, DateTime start, DateTime end);
}
