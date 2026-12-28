namespace SoulPilates.Modules.Scheduling.Contracts;

public sealed record RentalSession(string Id, string? ClassBlueprintId, string? FreelanceStaffId,
    string ClassName, string Format, string? FreelanceFormat, string InstructorName,
    DateTime StartTime, DateTime EndTime, int Capacity, int CurrentBookings, string Status,
    int? FreelanceHeadcount, string? FreelanceBillingMode, string? FreelancePackageId,
    string? FreelanceInvoiceId, decimal? FreelanceChargeAmount);

public interface IRentalSchedule
{
    Task<Dictionary<string, int>> CountSessionsAsync(List<string> staffIds);
    Task<List<RentalSession>> GetSessionsAsync(int limit);
}
