namespace SoulPilates.Modules.Payroll.Contracts;

public interface IBonusService
{
    Task<Bonus> RecordBonusAsync(Bonus bonus);
    Task<IReadOnlyList<Bonus>> ListBonusesByMonthAsync(int month, int year);
    Task<Bonus> MarkBonusPaidAsync(string bonusId);
    Task DeleteBonusAsync(string bonusId);
}

public interface IMonthLock
{
    Task AssertOpenAsync(int year, int month);
}
