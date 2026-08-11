namespace SoulPilates.Core.DTOs;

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
