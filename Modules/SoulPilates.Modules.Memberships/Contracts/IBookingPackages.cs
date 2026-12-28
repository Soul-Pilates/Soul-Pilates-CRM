namespace SoulPilates.Modules.Memberships.Contracts;

public interface IBookingPackages
{
    Task<bool> HasActiveAsync(string clientId);
    Task<string?> FindRentalPackageAsync(string clientId, string format, int creditsNeeded);
    Task<ClientPackage?> FindValuedAsync(string clientId, string format);
    Task GrantBogoAsync(string clientId, string attendanceId);
}
