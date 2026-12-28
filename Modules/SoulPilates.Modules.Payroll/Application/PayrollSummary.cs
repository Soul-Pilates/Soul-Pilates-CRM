using MongoDB.Driver;
using SoulPilates.Modules.Payroll.Contracts;

namespace SoulPilates.Modules.Payroll.Application;

internal sealed class PayrollSummary(IMongoDatabase db) : IPayrollSummary
{
    private static readonly string[] CountingAttendanceStatuses = { "CHECKED_IN", "ARRIVED" };
    private readonly IMongoCollection<CalendarSession> _sessions = db.GetCollection<CalendarSession>("CalendarSessions");
    private readonly IMongoCollection<Attendance> _attendances = db.GetCollection<Attendance>("Attendances");

    // Classes taught is never admin-entered — it mirrors PayrollService's own
    // instructor session scope exactly (CompletedSessions in the month) so
    // this always matches what payroll/the instructor portal already count.
    public async Task<int> ComputeClassesTaughtAsync(string staffId, int year, int month, CancellationToken ct)
    {
        var start = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddMonths(1).AddTicks(-1);
        return (int)await _sessions.CountDocumentsAsync(
            s => s.InstructorId == staffId
                && s.StartTime >= start && s.StartTime <= end
                && s.Status == "COMPLETED"
                && s.Origin != "BLOCK",
            cancellationToken: ct);
    }

    // Studio-wide (not per-receptionist) — there is no data linking a specific
    // checked-in attendee or package sale to the receptionist who handled it,
    // so every reception staff member sees the same real number for the month,
    // exactly like the legacy ReceptionistKpiService's revenue/package tiers.
    public async Task<int> ComputeHeadcountAsync(int year, int month, CancellationToken ct)
    {
        var start = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddMonths(1);
        var sessionIds = await _sessions
            .Find(s => s.StartTime >= start && s.StartTime < end && s.Status == "COMPLETED")
            .Project(s => s.Id)
            .ToListAsync(ct);
        if (sessionIds.Count == 0) return 0;

        var clientIds = await _attendances
            .Find(Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.In(a => a.CalendarSessionId, sessionIds),
                Builders<Attendance>.Filter.In(a => a.Status, CountingAttendanceStatuses)))
            .Project(a => a.ClientId)
            .ToListAsync(ct);
        return clientIds.Distinct().Count();
    }

    private readonly IMongoCollection<RefereePayout> _payouts = db.GetCollection<RefereePayout>("RefereePayouts");

    public Task<List<PayrollRun>> EndingInAsync(DateTime start, DateTime end) =>
        db.GetCollection<PayrollRun>("PayrollRuns").Find(p => p.PeriodEnd >= start && p.PeriodEnd <= end).ToListAsync();

    public Task<List<RefereePayout>> PayoutsAsync(int year, int month) =>
        _payouts.Find(r => r.Year == year && r.Month == month).ToListAsync();

    public Task<List<RefereePayout>> PartnerPayoutsAsync(string partnerId, int year, int month) =>
        _payouts.Find(r => r.PartnerId == partnerId && r.Year == year && r.Month == month)
            .SortBy(r => r.CreatedAt).ToListAsync();
}
