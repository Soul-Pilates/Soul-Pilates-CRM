using MongoDB.Driver;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

public class CashReconciliationService : ICashReconciliationService
{
    private readonly IMongoCollection<CashReconciliation> _reconciliations;
    private readonly IAnalyticsService _analytics;

    public CashReconciliationService(MongoDbContext db, IAnalyticsService analytics)
    {
        _reconciliations = db.GetCollection<CashReconciliation>("CashReconciliations");
        _analytics = analytics;

        _reconciliations.Indexes.CreateOne(new CreateIndexModel<CashReconciliation>(
            Builders<CashReconciliation>.IndexKeys.Ascending(x => x.Date), new CreateIndexOptions { Unique = true }));
    }

    private static DateTime DayStart(DateTime date) => date.Date;

    // Reuses the same real-Payment-rows aggregation the Money Tracker cards
    // and /admin/analytics already use — a single source of truth for "how
    // much cash actually came in today", never a separately-maintained total.
    private async Task<decimal> ComputeSystemCashAsync(DateTime dayStart, CancellationToken ct)
    {
        var range = new Core.DTOs.AnalyticsRangeQuery { StartDate = dayStart, EndDate = dayStart.AddDays(1) };
        var rows = await _analytics.GetPaymentMethodDistributionAsync(range);
        return rows.FirstOrDefault(r => string.Equals(r.Method, "CASH", StringComparison.OrdinalIgnoreCase))?.RevenueVnd ?? 0m;
    }

    public async Task<CashReconciliationDayDto> GetDayAsync(DateTime date, CancellationToken ct = default)
    {
        var dayStart = DayStart(date);
        var liveCash = await ComputeSystemCashAsync(dayStart, ct);
        var existing = await _reconciliations.Find(x => x.Date == dayStart).FirstOrDefaultAsync(ct);

        return new CashReconciliationDayDto
        {
            Date = dayStart,
            SystemCashAmountVnd = liveCash,
            IsReconciled = existing is not null,
            CountedCashAmountVnd = existing?.CountedCashAmountVnd,
            VarianceVnd = existing?.VarianceVnd,
            Note = existing?.Note,
            ReconciledByName = existing?.ReconciledByName,
            ReconciledAt = existing?.ReconciledAt,
            SystemCashAmountAtReconciliationVnd = existing?.SystemCashAmountVnd,
        };
    }

    public async Task<CashReconciliationDayDto> SubmitAsync(
        DateTime date,
        decimal countedCashAmountVnd,
        string? note,
        string? staffId,
        string staffName,
        CancellationToken ct = default)
    {
        var dayStart = DayStart(date);
        var systemCash = await ComputeSystemCashAsync(dayStart, ct);
        var variance = countedCashAmountVnd - systemCash;

        var existing = await _reconciliations.Find(x => x.Date == dayStart).FirstOrDefaultAsync(ct);
        var row = new CashReconciliation
        {
            Id = existing?.Id,
            Date = dayStart,
            SystemCashAmountVnd = systemCash,
            CountedCashAmountVnd = countedCashAmountVnd,
            VarianceVnd = variance,
            Note = note,
            ReconciledByStaffId = staffId,
            ReconciledByName = staffName,
            ReconciledAt = DateTime.UtcNow,
        };

        await _reconciliations.ReplaceOneAsync(
            x => x.Date == dayStart,
            row,
            new ReplaceOptions { IsUpsert = true },
            ct);

        return new CashReconciliationDayDto
        {
            Date = dayStart,
            SystemCashAmountVnd = systemCash,
            IsReconciled = true,
            CountedCashAmountVnd = countedCashAmountVnd,
            VarianceVnd = variance,
            Note = note,
            ReconciledByName = staffName,
            ReconciledAt = row.ReconciledAt,
            SystemCashAmountAtReconciliationVnd = systemCash,
        };
    }
}
