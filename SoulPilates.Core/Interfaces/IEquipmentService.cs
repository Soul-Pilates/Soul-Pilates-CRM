using SoulPilates.Core.Entities;

namespace SoulPilates.Core.Interfaces;

/// <summary>
/// CRUD service for the studio's dynamic <see cref="Equipment"/> catalogue.
/// Equipment items are stored in their own Mongo collection and referenced
/// by <see cref="ClassBlueprint.EquipmentId"/> at authoring time.
/// </summary>
public interface IEquipmentService
{
    // ── Admin CRUD ────────────────────────────────────────────────────────────

    /// <summary>Returns all equipment items ordered by SortOrder ASC, then CreatedAt ASC.</summary>
    Task<List<Equipment>> GetAllAsync(CancellationToken ct = default);

    /// <summary>Returns a single item by id, or null if not found.</summary>
    Task<Equipment?> GetByIdAsync(string id, CancellationToken ct = default);

    /// <summary>Inserts a new equipment item. Sets CreatedAt and returns the saved document with id.</summary>
    Task<Equipment> CreateAsync(Equipment item, CancellationToken ct = default);

    /// <summary>
    /// Replaces the equipment document (full update). The caller must supply
    /// the existing id. Returns the saved document.
    /// Throws <see cref="KeyNotFoundException"/> if id is not found.
    /// </summary>
    Task<Equipment> UpdateAsync(string id, Equipment update, CancellationToken ct = default);

    /// <summary>
    /// Deletes the equipment item. No-op if id is not found.
    /// Note: does NOT remove existing blueprint references — those continue
    /// to display the equipment name snapshot stored in ClassBlueprint.EquipmentType.
    /// </summary>
    Task DeleteAsync(string id, CancellationToken ct = default);

    // ── Image helpers ─────────────────────────────────────────────────────────

    /// <summary>Sets the image URL on the equipment document after a successful media upload.</summary>
    Task UpdateImageUrlAsync(string id, string? url, CancellationToken ct = default);

    // ── Public-facing ─────────────────────────────────────────────────────────

    /// <summary>
    /// Returns all active equipment items ordered by SortOrder ASC.
    /// Used by the customer booking page to build dynamic filter pills.
    /// </summary>
    Task<List<Equipment>> GetActiveAsync(CancellationToken ct = default);
}
