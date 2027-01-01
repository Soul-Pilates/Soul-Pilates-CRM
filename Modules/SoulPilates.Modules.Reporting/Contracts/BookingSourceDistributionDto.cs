namespace SoulPilates.Modules.Reporting.Contracts;

/// <summary>
/// Booking-source distribution for a date window.
/// Industry-standard metric: how are clients discovering/booking?
/// </summary>
public class BookingSourceDistributionDto
{
    public string Source { get; set; } = string.Empty;   // "ONLINE", "WALK_IN", "ADMIN"
    public int BookingCount { get; set; }
    public decimal Share { get; set; }
}

/// <summary>
/// Payment-method distribution for a date window.
/// Industry-standard metric: which payment methods drive revenue?
/// </summary>
public class PaymentMethodDistributionDto
{
    public string Method { get; set; } = string.Empty;   // "PACKAGE_CREDIT", "STRIPE_DEPOSIT", "STRIPE_FULL", "PAY_AT_STUDIO"
    public int BookingCount { get; set; }
    public decimal RevenueVnd { get; set; }
    public decimal Share { get; set; }
}

/// <summary>
/// Yearly revenue vs expenses month-by-month for the dashboard chart.
/// Replaces the hardcoded dummy data in admin/index.astro.
/// </summary>
public class MonthlyRevenueExpenseDto
{
    public string Month { get; set; } = string.Empty;   // "Jan", "Feb", etc.
    public int Year { get; set; }
    public decimal RevenueVnd { get; set; }
    public decimal ExpensesVnd { get; set; }
}
