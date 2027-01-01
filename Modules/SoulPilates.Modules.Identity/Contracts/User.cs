using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Identity.Contracts;

public class User : BaseEntity
{
    public string Name { get; set; } = null!;
    public string Email { get; set; } = null!;
    public string PasswordHash { get; set; } = null!;

    public string Role { get; set; } = null!; // e.g., "Admin", "Instructor"

    /// <summary>
    /// P3-S09 — link from the login identity to the operational
    /// <see cref="SoulPilates.Modules.Staff.Contracts.Staff"/> row this user represents. Null for Admin
    /// and Owner roles (no Staff entry), and for instructor users
    /// that <see cref="SoulPilates.Modules.Identity.Application.UserStaffLinker"/>
    /// could not unambiguously resolve at startup. The
    /// <c>InstructorController</c> reads this from the JWT and
    /// gracefully degrades to a "profile setup pending" banner when
    /// unresolved.
    /// </summary>
    [BsonRepresentation(BsonType.ObjectId)]
    public string? StaffId { get; set; }

    public decimal? BaseSalary { get; set; }
    public decimal? FixedCommissionRate { get; set; }
    public bool TieredCommissionStatus { get; set; }

    /// <summary>
    /// P5-PWA — per-user notification overrides. Null for users who have
    /// never touched their notification settings; the publisher treats
    /// null as "all defaults from the matrix".
    /// </summary>
    public NotificationPreferences? NotificationPreferences { get; set; }

    /// <summary>
    /// When true, the user must change their password before accessing the portal.
    /// Set to true when an admin creates an initial password for a staff member.
    /// Cleared to false when the user successfully sets their own password via
    /// the forced change-password flow.
    /// </summary>
    public bool MustChangePassword { get; set; } = false;

    /// <summary>
    /// Per-user grants of admin page modules (keys from
    /// <see cref="RoleModuleDefinition.Key"/>, e.g. "clients"). These are ADDED
    /// on top of whatever the user's <see cref="Role"/> already unlocks via
    /// <c>RoleAccessSettings</c>, letting an admin give a specific instructor
    /// access to individual admin pages without changing their role. Emitted as
    /// <c>module</c> claims in the JWT at login and enforced by the
    /// <c>Module:{key}</c> authorization policy. Empty for most users.
    /// </summary>
    public List<string> AllowedAdminModules { get; set; } = new();

    /// <summary>
    /// When true, <see cref="AllowedAdminModules"/> is the AUTHORITATIVE list of
    /// admin pages this user may access — it fully replaces the role defaults
    /// (pages can be both granted and revoked per user). When false, the user
    /// simply inherits their <see cref="Role"/>'s default access. Toggled by the
    /// admin "Users &amp; Access" page; enforced via the <c>access_mode=custom</c>
    /// JWT claim + the <c>Module:{key}</c> policy.
    /// </summary>
    public bool UseCustomModuleAccess { get; set; } = false;
}
