using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Core.Entities;

/// <summary>
/// A named piece of studio equipment that can be assigned to class blueprints.
/// Stored in its own MongoDB collection so admins can manage the catalogue
/// without code changes. Each entry carries display metadata (description, image)
/// that surfaces on the customer booking portal and the class-type selection.
/// </summary>
public class Equipment : BaseEntity
{
    /// <summary>Human-readable display name, e.g. "Reformer", "Wunda Chair".</summary>
    public string Name { get; set; } = null!;

    /// <summary>
    /// Short customer-facing description shown on the booking portal and the
    /// private class-type picker. Markdown not supported — plain text only.
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    /// CDN/storage URL for the equipment hero image. Uploaded via
    /// <c>POST /api/media/equipment-image/{id}</c> and re-encoded to WebP.
    /// Null = no image uploaded yet (UI falls back to a placeholder icon).
    /// </summary>
    public string? ImageUrl { get; set; }

    /// <summary>
    /// When false the equipment is hidden from filter pills and the blueprint
    /// dropdown without deleting historical data. Default true.
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Display order for the filter bar and dropdown. Lower numbers appear first.
    /// Default 0 (insertion order is the tiebreaker within the same value).
    /// </summary>
    public int SortOrder { get; set; } = 0;
}
