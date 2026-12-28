using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Notifications.Contracts;

/// <summary>
/// PWA push subscription registered by a user's browser. One document per
/// device × user pair, so a single user can receive notifications on phone +
/// desktop + tablet simultaneously.
///
/// Indexed by <c>UserId</c> for fan-out reads, and by a SHA-256 hash of
/// <c>Endpoint</c> for unique-constraint enforcement (the full endpoint URL
/// can be very long and isn't well-suited as a Mongo unique-index key).
/// </summary>
public class PushSubscription : BaseEntity
{
    /// <summary>The user this device belongs to.</summary>
    [BsonRepresentation(BsonType.ObjectId)]
    public string UserId { get; set; } = null!;

    /// <summary>FCM / APNs / Mozilla autopush endpoint URL.</summary>
    public string Endpoint { get; set; } = null!;

    /// <summary>SHA-256 of Endpoint, used as the unique-index key.</summary>
    public string EndpointHash { get; set; } = null!;

    /// <summary>Browser's encryption public key (P-256 ECDH).</summary>
    public string P256dh { get; set; } = null!;

    /// <summary>Shared auth secret used to derive the content-encryption key.</summary>
    public string Auth { get; set; } = null!;

    /// <summary>Friendly user-agent string so the user can identify devices in settings.</summary>
    public string? UserAgent { get; set; }

    /// <summary>When this subscription last successfully delivered a payload.</summary>
    public DateTime? LastDeliveredAt { get; set; }

    /// <summary>Consecutive 410/404 responses; we prune after 5.</summary>
    public int ConsecutiveFailures { get; set; }
}
