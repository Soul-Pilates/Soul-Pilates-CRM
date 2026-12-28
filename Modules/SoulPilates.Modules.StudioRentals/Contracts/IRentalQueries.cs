namespace SoulPilates.Modules.StudioRentals.Contracts;

public sealed record RentalPackage(string Id, string ClientId, string? InvoiceLineId, string Format,
    int TotalCredits, int CreditsRemaining, string Status, DateTime ActivationDate, DateTime? ExpiryDate);

public sealed record RentalSession(string Id, string? ClassBlueprintId, string? FreelanceStaffId,
    string ClassName, string Format, string? FreelanceFormat, string InstructorName,
    DateTime StartTime, DateTime EndTime, int Capacity, int CurrentBookings, string Status,
    int? FreelanceHeadcount, string? FreelanceBillingMode, string? FreelancePackageId,
    string? FreelanceInvoiceId, decimal? FreelanceChargeAmount);

public sealed record RentalInvoice(string Id, string InvoiceNumber, string Status, decimal TotalNet);

public interface IRentalQueries
{
    Task<Dictionary<string, int>> CountSessionsAsync(List<string> staffIds);
    Task<List<RentalSession>> GetSessionsAsync(int limit);
    Task<List<RentalPackage>> GetClientPackagesAsync(List<string> clientIds);
    Task<List<RentalPackage>> GetPackagesAsync(List<string> packageIds);
    Task<Dictionary<string, string>> GetLineProductsAsync(List<string> clientIds, List<string> lineIds);
    Task<Dictionary<string, RentalInvoice>> GetInvoicesAsync(List<string> ids);
    Task<Dictionary<string, decimal>> GetPaymentsAsync(List<string> invoiceIds);
}
