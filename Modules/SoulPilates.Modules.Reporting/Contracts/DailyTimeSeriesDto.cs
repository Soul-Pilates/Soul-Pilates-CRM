namespace SoulPilates.Modules.Reporting.Contracts;

/// <summary>
/// A single date+value data point for time-series charts.
/// Used for daily revenue, daily classes, daily profit charts
/// on the analytics page (maps to CSV Analytics sheet rows).
/// </summary>
public class DailyTimeSeriesDto
{
    public DateTime Date { get; set; }
    public decimal Value { get; set; }
}
