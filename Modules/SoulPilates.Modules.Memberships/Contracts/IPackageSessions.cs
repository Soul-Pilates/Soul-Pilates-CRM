namespace SoulPilates.Modules.Memberships.Contracts;

public record PackageSession(string? ClassName, DateTime StartTime, string? InstructorName);

public interface IPackageSessions
{
    Task<PackageSession?> FindAsync(string attendanceId);
}
