using MongoDB.Driver;
using SoulPilates.Modules.Scheduling.Contracts;

namespace SoulPilates.Modules.Scheduling.Application;

internal sealed class RentalSchedule(IMongoDatabase db) : IRentalSchedule
{
    private readonly IMongoCollection<CalendarSession> _sessions = db.GetCollection<CalendarSession>("CalendarSessions");

    public async Task<Dictionary<string, int>> CountSessionsAsync(List<string> staffIds) =>
        (await _sessions.Find(s => s.IsFreelance && staffIds.Contains(s.FreelanceStaffId!))
            .Project(s => s.FreelanceStaffId!).ToListAsync())
            .GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());

    public Task<List<RentalSession>> GetSessionsAsync(int limit) =>
        _sessions.Find(s => s.IsFreelance).SortByDescending(s => s.StartTime).Limit(limit)
            .Project(s => new RentalSession(s.Id!, s.ClassBlueprintId, s.FreelanceStaffId, s.ClassName,
                s.Format, s.FreelanceFormat, s.InstructorName, s.StartTime, s.EndTime, s.Capacity,
                s.CurrentBookings, s.Status, s.FreelanceHeadcount, s.FreelanceBillingMode,
                s.FreelancePackageId, s.FreelanceInvoiceId, s.FreelanceChargeAmount))
            .ToListAsync();
}
