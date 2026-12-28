namespace SoulPilates.Modules.Reporting.Contracts;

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

    /// <summary>
    /// Packages purchased in the window that are attributable to this instructor:
    /// the buyer's most recent attended class before the purchase was this
    /// instructor's (last-touch attribution). Reveals who best converts attendees
    /// into package buyers.
    /// </summary>
    public int PackagesSold { get; set; }

    /// <summary>
    /// Classes this instructor taught per package they converted
    /// (<see cref="TotalClasses"/> ÷ <see cref="PackagesSold"/>, 2 dp). Null when
    /// they converted no packages. Lower = more efficient at turning attendees
    /// into buyers.
    /// </summary>
    public double? ClassesPerPackage { get; set; }
}
