namespace SoulPilates.Modules.Scheduling.Contracts;

public interface IInstructorSchedule
{
    Task<List<InstructorScheduleEntryDto>> GetUpcomingScheduleAsync(string? staffId);
    Task<Dictionary<int, int>> GetClassDaysAsync(string? staffId, int? year, int? month);
    Task<(int Students, int Classes)> GetGroupHeadcountAsync(string staffId, DateTime periodStart, DateTime periodEnd);
}
