using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Core.Entities;

/// <summary>
/// P5-PWA — 48-hour collapse window for <see cref="Notifications.NotificationCategory.LowStock"/>
/// alerts. One row per SKU; the TTL index on <see cref="FiredAt"/> auto-expires
/// the document after 48 hours so the same SKU can re-alert on the next dip.
///
/// Without this guard a busy POS shift could trigger the same "⚠ Low stock"
/// notification dozens of times per hour as every sale dips below the threshold.
/// </summary>
public class LowStockAlert : BaseEntity
{
    /// <summary>The SKU that triggered the alert.</summary>
    [BsonRepresentation(BsonType.ObjectId)]
    public string SkuId { get; set; } = null!;

    /// <summary>When the first dip-below-threshold was detected.</summary>
    public DateTime FiredAt { get; set; }
}
