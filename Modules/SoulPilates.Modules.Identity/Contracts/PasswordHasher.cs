using BCrypt.Net;

namespace SoulPilates.Modules.Identity.Contracts;

/// <summary>
/// Shared password hashing utility using BCrypt.
/// Used by both CRM admin users and customer accounts.
/// </summary>
public static class PasswordHasher
{
    private const int WorkFactor = 12;

    public static string Hash(string plainPassword)
    {
        return BCrypt.Net.BCrypt.HashPassword(plainPassword, WorkFactor);
    }

    public static bool Verify(string plainPassword, string hashedPassword)
    {
        return BCrypt.Net.BCrypt.Verify(plainPassword, hashedPassword);
    }
}
