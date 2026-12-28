namespace SoulPilates.Modules.Reporting.Contracts;

/// <summary>
/// Extended month summary KPIs matching the CSV Analytics sheet header.
/// Supplements the real-time <see cref="DashboardKpisDto"/> with deeper
/// month-level metrics the operator uses for monthly reporting.
/// </summary>
public class MonthSummaryKpisDto
{
    // Revenue
    public decimal TotalRevenueVnd { get; set; }
    public decimal SingleClassRevenueVnd { get; set; }
    public decimal PackageRevenueVnd { get; set; }
    public decimal MerchandiseRevenueVnd { get; set; }
    public decimal RentalRevenueVnd { get; set; }

    // Averages
    public decimal DailyAverageRevenueVnd { get; set; }
    public decimal DailyAverageNewClients { get; set; }
    public decimal MonthlyProjectionVnd { get; set; }
    public decimal DailyAveragePeopleInStudio { get; set; }

    // Counts
    public int PackagesSold { get; set; }
    public int SingleGroupClassesSold { get; set; }
    public int SinglePrivateClassesSold { get; set; }
    public int NewClients { get; set; }
    public decimal AvgGroupClassOccupancy { get; set; }

    // Classes
    public int TotalClasses { get; set; }
    public decimal DailyAverageClasses { get; set; }
    public int TotalGroupClasses { get; set; }
    public int TotalPrivateClasses { get; set; }

    // Bookings — total attended/booked seats in the window (sum of quantity).
    public int TotalBookings { get; set; }

    // Customer engagement
    public int RecurringCustomers { get; set; }
    public int OneTimeCustomers { get; set; }
    public int PackageClassesOwed { get; set; }

    // Days used for averages
    public int DaysWithActivity { get; set; }
}

/// <summary>
/// One studio-month's class tally: how many group, private and total classes the
/// studio actually taught that month. "Taught" = a non-freelance session that was
/// COMPLETED and had at least one attendee who arrived / checked in — so empty or
/// all-no-show slots and not-yet-held classes are excluded. Months are bucketed by
/// studio-local (Asia/Ho_Chi_Minh) calendar month.
/// </summary>
public class MonthlyClassCountDto
{
    /// <summary>Studio-local month key, "yyyy-MM" (e.g. "2026-07").</summary>
    public string Month { get; set; } = "";
    /// <summary>Human label, e.g. "Jul 2026".</summary>
    public string MonthLabel { get; set; } = "";
    public int GroupClasses { get; set; }
    public int PrivateClasses { get; set; }
    public int TotalClasses { get; set; }
}
