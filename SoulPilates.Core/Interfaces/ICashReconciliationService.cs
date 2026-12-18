using SoulPilates.Core.DTOs;

namespace SoulPilates.Core.Interfaces;

public interface ICashReconciliationService
{
    /// <summary>Live system cash total for the day plus any existing reconciliation.</summary>
    Task<CashReconciliationDayDto> GetDayAsync(DateTime date, CancellationToken ct = default);

    /// <summary>Upserts the reconciliation for the day, snapshotting the system cash total now.</summary>
    Task<CashReconciliationDayDto> SubmitAsync(
        DateTime date,
        decimal countedCashAmountVnd,
        string? note,
        string? staffId,
        string staffName,
        CancellationToken ct = default);
}
