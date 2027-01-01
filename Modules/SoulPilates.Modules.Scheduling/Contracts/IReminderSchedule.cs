namespace SoulPilates.Modules.Scheduling.Contracts;

public interface IReminderSchedule
{
    Task<List<CalendarSession>> StartingAsync(DateTime windowStart, DateTime windowEnd, CancellationToken ct);
    Task<List<Attendance>> ForReminderAsync(List<string> sessionIds, string windowTag, CancellationToken ct);
    Task<List<CalendarSession>> EndingAsync(DateTime windowStart, DateTime windowEnd, CancellationToken ct);
    Task<List<Attendance>> ForReviewAsync(List<string> sessionIds, string tag, CancellationToken ct);
    Task<bool> IsFirstAttendedClassAsync(string clientId, DateTime thisSessionStart, CancellationToken ct);
    Task<List<CalendarSession>> InstructorsDueAsync(DateTime windowStart, DateTime windowEnd, CancellationToken ct);
    Task MarkInstructorAsync(string sessionId, CancellationToken ct);
    Task MarkAsync(string attendanceId, string tag, CancellationToken ct);
    Task<Attendance?> LastCheckInAsync(string clientId, CancellationToken ct);
    Task<Dictionary<string, int>> CheckInCountsAsync(CancellationToken ct);
}
