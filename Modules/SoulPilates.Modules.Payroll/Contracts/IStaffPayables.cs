namespace SoulPilates.Modules.Payroll.Contracts;

public interface IStaffPayables
{
    Task<StaffPayable?> FindAsync(int year, int month, string name, CancellationToken ct);
    Task<List<StaffPayable>> ListAsync(int year, int month, CancellationToken ct);
    Task<List<string>> NamesAsync(int year, int month, CancellationToken ct);
    Task SaveAsync(StaffPayable row, bool insert, CancellationToken ct);
}
