using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Notifications.Contracts;

/// <summary>
/// Per-(category, role) configuration row managed by the superadmin from
/// the Notification Matrix UI in Global Settings. The
/// <see cref="Services.NotificationPublisher"/> consults exactly one of
/// these per <c>PublishAsync</c> call to decide whether to fire.
///
/// <para>One row per <c>(Category, Role)</c> pair. The
/// <see cref="Services.NotificationRuleService.SeedDefaultsAsync"/> hosted
/// startup task makes sure every pair has a row so the admin UI never has
/// to handle "missing matrix cell" cases.</para>
/// </summary>
public class NotificationRule : BaseEntity
{
    /// <summary>Stored as a string for forward-compat — re-numbering the
    /// enum cannot orphan existing rows.</summary>
    [BsonRepresentation(BsonType.String)]
    public NotificationCategory Category { get; set; }

    /// <summary>Login role this rule applies to: <c>Admin</c>,
    /// <c>Instructor</c>, or <c>Manager</c>.</summary>
    public string Role { get; set; } = null!;

    /// <summary>Default-on for every user in the role.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// When true, individual user preferences for this category are
    /// ignored — the rule is the sole source of truth. Used for
    /// compliance-flavoured categories the studio always wants to push
    /// regardless of personal preference.
    /// </summary>
    public bool IsLocked { get; set; }

    /// <summary>
    /// When true and a push delivery returns 0 devices, the publisher
    /// falls back to email. Off-by-default categories with this flag set
    /// to false simply drop on missed push.
    /// </summary>
    public bool EmailFallbackEnabled { get; set; } = true;

    /// <summary>
    /// SPM-127 — transient (NOT persisted): true for combinations hard-locked OFF by
    /// product decision (SPM-102) that can never be re-enabled from the matrix. Set by
    /// <see cref="Services.NotificationRuleService.GetAllAsync"/> so the admin UI can
    /// render a non-editable lock affordance instead of editable toggles.
    /// </summary>
    [BsonIgnore]
    public bool IsHardLocked { get; set; }
}
