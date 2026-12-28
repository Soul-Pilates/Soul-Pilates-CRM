namespace SoulPilates.Modules.Staff.Contracts;

public interface IStaffDirectory
{
    Task<List<Staff>> ListActiveInstructorsAsync();
    Task<InstructorProfileDto?> GetProfileAsync(string? staffId);
    Task<Staff?> GetAsync(string id);
    Task<Staff?> FindByUserAsync(string? userId, string? email);
    Task<List<Staff>> FindLinkCandidatesAsync(string email, CancellationToken ct);
    Task SetUserIdAsync(string staffId, string? userId);
}
