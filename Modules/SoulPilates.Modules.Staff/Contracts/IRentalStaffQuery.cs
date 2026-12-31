namespace SoulPilates.Modules.Staff.Contracts;

public sealed record RentalStaff(string Id, string? StudioRentalClientId, string Name,
    string? Email, string? Phone, DateTime CreatedAt);

public interface IRentalStaffQuery
{
    Task<List<RentalStaff>> FindInstructorsAsync(string? search);
    Task<Dictionary<string, string?>> GetLinkedClientsAsync(List<string> staffIds);
}
