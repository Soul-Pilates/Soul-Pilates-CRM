namespace SoulPilates.Modules.Identity.Contracts;

public interface IRescheduleHistory
{
    Task<IReadOnlyList<DateTime>?> GetUsageAsync(string clientId);
    Task RecordAsync(string clientId, string attendanceId);
    Task<bool> ResetAsync(string clientId);
}
