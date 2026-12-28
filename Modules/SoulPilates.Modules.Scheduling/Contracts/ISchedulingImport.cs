namespace SoulPilates.Modules.Scheduling.Contracts;

public interface ISchedulingImport
{
    Task InsertAttendanceAsync(Attendance item, CancellationToken ct);
    Task InsertCalendarSessionAsync(CalendarSession item, CancellationToken ct);
    Task InsertClassBlueprintAsync(ClassBlueprint item, CancellationToken ct);
    Task ReplaceClassBlueprintAsync(ClassBlueprint item, CancellationToken ct);
    Task<List<ClassBlueprint>> ListBlueprintsAsync(CancellationToken ct);
    Task<ClassBlueprint?> BlueprintForFormatAsync(string format, CancellationToken ct);
    Task<bool> HasBlueprintAsync(string name, string? format, CancellationToken ct);
    Task<List<Attendance>> UnlinkedAttendancesAsync(CancellationToken ct);
    Task<Attendance?> FindBookingAsync(string clientId, DateTime start, DateTime end, CancellationToken ct);
    Task<List<Attendance>> CheckedInAsync(string sessionId, CancellationToken ct);
    Task<List<CalendarSession>> CompletedAsync(DateTime start, DateTime end, CancellationToken ct);
    Task<List<CalendarSession>> SessionsForDayAsync(DateTime start, DateTime end, CancellationToken ct);
    Task<long> CountAttendancesAsync(string sessionId, CancellationToken ct);
    Task LinkAttendancesAsync(List<string?> ids, string sessionId, CancellationToken ct);
    Task EnrichBookingAsync(Attendance existing, string reference, string? email, string? phone, bool online, CancellationToken ct);
    Task<long> CountSessionsAsync(string id, CancellationToken ct);
    Task ReassignSessionsAsync(string oldId, string newId, CancellationToken ct);
    Task<long> CountFreelanceSessionsAsync(string id, CancellationToken ct);
    Task ReassignFreelanceSessionsAsync(string oldId, string newId, CancellationToken ct);
    Task<long> CountBlueprintsAsync(string id, CancellationToken ct);
    Task ReassignBlueprintsAsync(string oldId, string newId, string name, CancellationToken ct);
}
