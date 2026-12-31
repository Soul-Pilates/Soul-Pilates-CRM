namespace SoulPilates.Modules.Memberships.Contracts;

public sealed record RentalPackage(string Id, string ClientId, string? InvoiceLineId, string Format,
    int TotalCredits, int CreditsRemaining, string Status, DateTime ActivationDate, DateTime? ExpiryDate);

public interface IRentalPackages
{
    Task<List<RentalPackage>> GetClientPackagesAsync(List<string> clientIds);
    Task<List<RentalPackage>> GetPackagesAsync(List<string> packageIds);
}
