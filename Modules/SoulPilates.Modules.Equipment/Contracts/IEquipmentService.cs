namespace SoulPilates.Modules.Equipment.Contracts;

public interface IEquipmentService
{
    // ── Admin CRUD ────────────────────────────────────────────────────────────

    /// <summary>Returns all equipment items ordered by SortOrder ASC, then CreatedAt ASC.</summary>
    Task<List<EquipmentDto>> GetAllAsync(CancellationToken ct = default);

    /// <summary>Returns a single item by id, or null if not found.</summary>
    Task<EquipmentDto?> GetByIdAsync(string id, CancellationToken ct = default);

    /// <summary>Inserts a new equipment item. Sets CreatedAt and returns the saved document with id.</summary>
    Task<EquipmentDto> CreateAsync(EquipmentDto item, CancellationToken ct = default);

    /// <summary>
    /// Replaces the equipment document (full update). The caller must supply
    /// the existing id. Returns the saved document.
    /// Throws <see cref="KeyNotFoundException"/> if id is not found.
    /// </summary>
    Task<EquipmentDto> UpdateAsync(string id, EquipmentDto update, CancellationToken ct = default);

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
    Task<List<EquipmentDto>> GetActiveAsync(CancellationToken ct = default);
}
