namespace SoulPilates.Modules.Scheduling.Contracts;

public sealed record ReceptionistSession(string Id, DateTime StartTime);

public interface IPayrollSchedule
{
    Task<List<CalendarSession>> CompletedAsync(DateTime start, DateTime end, string? instructorId = null);
    Task<List<Attendance>> ArrivalsAsync(string? sessionId);
    Task<List<ReceptionistSession>> StudioSessionsAsync(DateTime start, DateTime nextMonth, CancellationToken ct);
    Task<List<Attendance>> StudioArrivalsAsync(List<string> sessionIds, CancellationToken ct);
    Task<int> ComputeClassesTaughtAsync(string staffId, int year, int month, CancellationToken ct);
    Task<int> ComputeHeadcountAsync(int year, int month, CancellationToken ct);
}
