using MongoDB.Driver;
using SoulPilates.Modules.Payroll.Contracts;

namespace SoulPilates.Modules.Payroll.Application;

internal sealed class PayrollSummary(IMongoDatabase db, IPayrollSchedule schedule) : IPayrollSummary
{
    public Task<int> ComputeClassesTaughtAsync(string staffId, int year, int month, CancellationToken ct) =>
        schedule.ComputeClassesTaughtAsync(staffId, year, month, ct);

    public Task<int> ComputeHeadcountAsync(int year, int month, CancellationToken ct) =>
        schedule.ComputeHeadcountAsync(year, month, ct);

    private readonly IMongoCollection<RefereePayout> _payouts = db.GetCollection<RefereePayout>("RefereePayouts");

    public Task<List<PayrollRun>> EndingInAsync(DateTime start, DateTime end) =>
        db.GetCollection<PayrollRun>("PayrollRuns").Find(p => p.PeriodEnd >= start && p.PeriodEnd <= end).ToListAsync();

    public Task<List<RefereePayout>> PayoutsAsync(int year, int month) =>
        _payouts.Find(r => r.Year == year && r.Month == month).ToListAsync();

    public Task<List<RefereePayout>> PartnerPayoutsAsync(string partnerId, int year, int month) =>
        _payouts.Find(r => r.PartnerId == partnerId && r.Year == year && r.Month == month)
            .SortBy(r => r.CreatedAt).ToListAsync();
}
