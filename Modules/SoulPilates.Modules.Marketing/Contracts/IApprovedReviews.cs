namespace SoulPilates.Modules.Marketing.Contracts;

public interface IApprovedReviews
{
    Task<int> CountForMonthAsync(int year, int month, CancellationToken ct = default);
    Task<int> CountForStaffAsync(string staffId, int year, int month, CancellationToken ct);
}
