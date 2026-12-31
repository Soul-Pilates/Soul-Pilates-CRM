namespace SoulPilates.Modules.Scheduling.Contracts;

public interface ICheckoutBookings
{
    Task<Attendance?> FindAsync(string? attendanceId);
    Task<Attendance?> FindOwnedAsync(string? attendanceId, string clientId);
    Task<CalendarSession?> SessionAsync(string? id);
    Task<ClassBlueprint?> BlueprintAsync(string id);
    Task<bool> ClaimAsync(Attendance reserved, DateTime expiry, string method, decimal due);
    Task<bool> PromoteAsync(string id, string method, int quantity, string sessionId, string? stripeReference);
    Task RecordMethodAsync(string id, string method, decimal due, string? packageId = null);
    Task<bool> RestoreBalanceAsync(Attendance booking, decimal paid, decimal due);
    Task ClearReservedMethodAsync(Attendance attendance);
    Task ConfirmAsync(string id);
}
