namespace SoulPilates.Modules.Payments.Contracts;

public sealed record ReviewPage(List<PaymentReview> Items, long Total, int Page);
public sealed record SyncResult(int Scanned, int Matched, int Flagged, DateTime CheckedAt);
public sealed record ReviewDecision(string Id, bool Resolve, string Note);
public interface IReconciliation
{
    Task<ReviewPage> ListAsync(bool resolved, string? search, int page, CancellationToken ct);
    Task<bool> DecideAsync(ReviewDecision decision, string actor, CancellationToken ct);
    Task<SyncResult?> SyncAsync(bool scheduled, CancellationToken ct);
}
