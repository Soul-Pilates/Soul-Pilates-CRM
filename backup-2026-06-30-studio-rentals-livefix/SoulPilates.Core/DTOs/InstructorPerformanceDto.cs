namespace SoulPilates.Core.DTOs;

/// <summary>
/// Per-instructor class count and booking metrics for a date window.
/// Maps to CSV Analytics sheet "Total Classes per Instructor".
/// </summary>
public class InstructorPerformanceDto
{
    public string InstructorId { get; set; } = string.Empty;
    public string InstructorName { get; set; } = string.Empty;
    public int TotalClasses { get; set; }
    public int GroupClasses { get; set; }
    public int PrivateClasses { get; set; }
    public int TotalBookings { get; set; }
    public int TotalCheckedIn { get; set; }
}
