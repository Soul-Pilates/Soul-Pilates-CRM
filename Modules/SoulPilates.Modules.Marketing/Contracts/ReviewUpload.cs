using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Marketing.Contracts;

/// <summary>
/// Manager-approval state of a receptionist review upload. New uploads start
/// <see cref="Pending"/>; only <see cref="Approved"/> uploads count toward the KPI.
/// </summary>
public enum ReviewApprovalStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,
}

/// <summary>
/// A screenshot of a Google review that a receptionist received and uploaded,
/// attributed to that receptionist and assigned to a calendar month. The month's
/// total upload count feeds the receptionist-KPI "Google reviews" metric additively
/// (on top of the admin-entered manual count — see <see cref="ReceptionistKpiMonthOverride.GoogleReviewCount"/>).
/// Image bytes live in object storage (RustFS/S3) via <c>IMediaStorage</c>; only the
/// storage key + public URL are persisted here.
/// </summary>
public class ReviewUpload : BaseEntity
{
    /// <summary>The receptionist this review is credited to.</summary>
    [BsonRepresentation(BsonType.ObjectId)]
    public string StaffId { get; set; } = null!;

    /// <summary>Staff display name captured at upload time (survives later renames).</summary>
    public string StaffNameSnapshot { get; set; } = string.Empty;

    // ── Period the review is assigned to ─────────────────────────
    public int Year { get; set; }
    public int Month { get; set; }

    // ── Stored image (via IMediaStorage) ─────────────────────────
    /// <summary>Deterministic storage key, e.g. "review-uploads/{id}.webp".</summary>
    public string ImageKey { get; set; } = string.Empty;
    /// <summary>Absolute public URL resolved from the key.</summary>
    public string ImageUrl { get; set; } = string.Empty;

    // ── Optional metadata ────────────────────────────────────────
    public string? ReviewerName { get; set; }
    /// <summary>Optional 1–5 star rating, if the receptionist records it.</summary>
    public int? Rating { get; set; }
    public string? Notes { get; set; }

    /// <summary>The date/time the image was added (the "added-date" shown in the gallery).</summary>
    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;

    // ── Manager-approval gate ────────────────────────────────────
    /// <summary>
    /// Approval state. New uploads are created <see cref="ReviewApprovalStatus.Pending"/>.
    /// Only <see cref="ReviewApprovalStatus.Approved"/> uploads are counted toward the KPI
    /// (see <c>ReceptionistKpiService.EffectiveGoogleReviewCount</c>). Additive by design —
    /// the manager's manual GoogleReviewCount path is unchanged.
    /// </summary>
    [BsonRepresentation(BsonType.String)]
    public ReviewApprovalStatus Status { get; set; } = ReviewApprovalStatus.Pending;

    /// <summary>Staff/admin id that approved or rejected this upload (from the JWT).</summary>
    [BsonRepresentation(BsonType.ObjectId)]
    public string? ApprovedByStaffId { get; set; }

    /// <summary>When the upload was approved or rejected.</summary>
    public DateTime? ApprovedAt { get; set; }

    /// <summary>Optional reason recorded when an upload is rejected.</summary>
    public string? RejectionReason { get; set; }
}
