namespace SoulPilates.Modules.Payroll.Contracts;

public interface IPayrollSummary
{
    Task<int> ComputeClassesTaughtAsync(string staffId, int year, int month, CancellationToken ct);
    Task<int> ComputeHeadcountAsync(int year, int month, CancellationToken ct);
    Task<List<PayrollRun>> EndingInAsync(DateTime start, DateTime end);
    Task<List<RefereePayout>> PayoutsAsync(int year, int month);
    Task<List<RefereePayout>> PartnerPayoutsAsync(string partnerId, int year, int month);
}
