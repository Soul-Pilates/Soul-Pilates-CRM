namespace SoulPilates.Modules.Marketing.Contracts;

/// <summary>One uploaded review image in the gallery view.</summary>
public class ReviewUploadDto
{
    public string Id { get; set; } = string.Empty;
    public string StaffId { get; set; } = string.Empty;
    public string StaffName { get; set; } = string.Empty;
    public int Year { get; set; }
    public int Month { get; set; }
    public string ImageUrl { get; set; } = string.Empty;
    public string? ReviewerName { get; set; }
    public int? Rating { get; set; }
    public string? Notes { get; set; }
    /// <summary>The date the image was added (ISO-8601, UTC).</summary>
    public DateTime UploadedAt { get; set; }

    // ── Manager-approval gate ────────────────────────────────────
    /// <summary>Approval state: "Pending", "Approved" or "Rejected".</summary>
    public string Status { get; set; } = "Pending";
    /// <summary>Staff/admin id that approved or rejected the upload, if any.</summary>
    public string? ApprovedByStaffId { get; set; }
    /// <summary>When the upload was approved or rejected (ISO-8601, UTC), if any.</summary>
    public DateTime? ApprovedAt { get; set; }
    /// <summary>Reason recorded when an upload was rejected, if any.</summary>
    public string? RejectionReason { get; set; }
}

/// <summary>Body for rejecting a review upload (optional reason).</summary>
public class ReviewRejectRequestDto
{
    public string? Reason { get; set; }
}

/// <summary>The manager's queue of pending review uploads across all receptionists.</summary>
public class ReviewPendingListDto
{
    /// <summary>Optional month filter that produced this list (null = all months).</summary>
    public int? Year { get; set; }
    public int? Month { get; set; }
    public int Count { get; set; }
    public List<ReviewUploadDto> Items { get; set; } = new();
}

/// <summary>The month's gallery for one receptionist plus its running total.</summary>
public class ReviewUploadListDto
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string StaffId { get; set; } = string.Empty;
    public int Count { get; set; }
    public List<ReviewUploadDto> Items { get; set; } = new();
}
