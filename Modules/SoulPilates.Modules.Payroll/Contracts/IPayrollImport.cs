namespace SoulPilates.Modules.Payroll.Contracts;

public interface IPayrollImport
{
    Task InsertPayrollRunAsync(PayrollRun item, CancellationToken ct);
    Task ReplacePayrollRunAsync(PayrollRun item, CancellationToken ct);
    Task<List<PayrollRun>> ListRunsAsync(CancellationToken ct);
    Task<PayrollRun?> FindRunAsync(DateTime start, DateTime end, CancellationToken ct);
    Task<long> CountBonusesAsync(string id, CancellationToken ct);
    Task ReassignBonusesAsync(string oldId, string newId, string name, CancellationToken ct);
}
