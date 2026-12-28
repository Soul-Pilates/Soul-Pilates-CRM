namespace SoulPilates.Modules.Reporting.Contracts;

/// <summary>
/// Revenue split by product type for a given date window.
/// Maps to the CSV Analytics sheet rows: Single Class Revenue,
/// Package Revenue, Merchandise Revenue, Studio Rental Revenue.
/// </summary>
public class RevenueBreakdownDto
{
    public decimal TotalRevenueVnd { get; set; }
    public decimal SingleClassRevenueVnd { get; set; }
    public decimal PackageRevenueVnd { get; set; }
    public decimal MerchandiseRevenueVnd { get; set; }
    public decimal RentalRevenueVnd { get; set; }
}
