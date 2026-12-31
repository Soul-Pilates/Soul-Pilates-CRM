using MongoDB.Driver;
using SoulPilates.Modules.Marketing.Contracts;

namespace SoulPilates.Modules.Marketing.Application;

internal sealed class ApprovedReviews(IMongoDatabase db) : IApprovedReviews
{
    private readonly IMongoCollection<ReviewUpload> _uploads = db.GetCollection<ReviewUpload>("ReviewUploads");

    public async Task<int> CountForMonthAsync(int year, int month, CancellationToken ct = default)
    {
        // Only APPROVED uploads count toward the KPI metric.
        var count = await _uploads.CountDocumentsAsync(
            x => x.Year == year && x.Month == month && x.Status == ReviewApprovalStatus.Approved,
            cancellationToken: ct);
        return (int)count;
    }

    public async Task<int> CountForStaffAsync(string staffId, int year, int month, CancellationToken ct) =>
        (int)await _uploads.CountDocumentsAsync(r => r.StaffId == staffId && r.Year == year &&
            r.Month == month && r.Status == ReviewApprovalStatus.Approved, cancellationToken: ct);
}
