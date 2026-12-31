namespace SoulPilates.Modules.Identity.Contracts;

/// <summary>
/// Seed settings for the default admin account — bound from the "AdminSeed"
/// section of appsettings.json (or overridden via environment variables in
/// Docker Compose using the double-underscore convention, e.g.
/// AdminSeed__Email / AdminSeed__Password).
///
/// The seeder runs once at startup and inserts the configured user only if
/// no account with that email already exists.  It never overwrites an existing
/// password hash.
/// </summary>
public class AdminSeedSettings
{
    /// <summary>When false the seeder is a no-op regardless of other fields.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>E-mail address used for login.  Stored lowercased + trimmed.</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>Plain-text bootstrap password — BCrypt-hashed before storage.</summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>Display name inserted into the User.Name field.</summary>
    public string Name { get; set; } = "Soul Pilates Admin";
}
