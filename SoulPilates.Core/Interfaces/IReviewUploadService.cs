using System.IO;
using SoulPilates.Core.DTOs;

namespace SoulPilates.Core.Interfaces;

/// <summary>
/// Receptionist-uploaded Google-review screenshots. Each upload is attributed to a
/// receptionist and assigned to a month; the month's count feeds the KPI "Google
/// reviews" metric additively (see <c>IReceptionistKpiService</c>).
/// </summary>
public interface IReviewUploadService
{
    /// <summary>
    /// Store an uploaded review image and record it for (staff, year, month).
    /// The stream is processed + persisted via <c>IMediaStorage</c> (WebP, EXIF-stripped).
    /// </summary>
    Task<ReviewUploadDto> AddAsync(
        string staffId,
        int year,
        int month,
        Stream imageStream,
        string? reviewerName,
        int? rating,
        string? notes,
        CancellationToken ct = default);

    /// <summary>All review uploads for one receptionist in one month, newest first.</summary>
    Task<ReviewUploadListDto> ListForStaffMonthAsync(string staffId, int year, int month, CancellationToken ct = default);

    /// <summary>
    /// Delete an upload (and its stored image). When <paramref name="requireStaffId"/> is
    /// non-null the row must belong to that receptionist (self-service delete); admins pass null.
    /// Returns false if not found or not owned.
    /// </summary>
    Task<bool> DeleteAsync(string id, string? requireStaffId, CancellationToken ct = default);

    /// <summary>
    /// Number of APPROVED uploaded reviews for a month across all receptionists (the value
    /// that feeds the KPI metric additively). Pending/Rejected uploads are excluded.
    /// </summary>
    Task<int> CountForMonthAsync(int year, int month, CancellationToken ct = default);

    // ── Manager-approval gate ────────────────────────────────────

    /// <summary>
    /// The manager review queue: pending uploads across all receptionists, newest first,
    /// optionally filtered to a single (year, month).
    /// </summary>
    Task<ReviewPendingListDto> ListPendingAsync(int? year, int? month, CancellationToken ct = default);

    /// <summary>
    /// Approve a pending upload so it counts toward the KPI. Records the approver and time.
    /// Returns null if the upload is not found.
    /// </summary>
    Task<ReviewUploadDto?> ApproveAsync(string id, string approverStaffId, CancellationToken ct = default);

    /// <summary>
    /// Reject an upload (with an optional reason) so it does not count toward the KPI.
    /// Records the approver and time. Returns null if the upload is not found.
    /// </summary>
    Task<ReviewUploadDto?> RejectAsync(string id, string approverStaffId, string? reason, CancellationToken ct = default);
}
