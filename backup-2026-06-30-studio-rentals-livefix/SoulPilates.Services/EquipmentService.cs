using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

/// <summary>
/// MongoDB-backed implementation of <see cref="IEquipmentService"/>.
///
/// The equipment collection is small (typically 3–10 items for a boutique studio)
/// so we keep the query patterns simple — no pagination, no complex projections.
/// All writes use read-modify-write to preserve unrelated fields on partial updates.
/// </summary>
public class EquipmentService : IEquipmentService
{
    private const string CollectionName = "Equipment";

    private readonly IMongoCollection<Equipment> _collection;

    public EquipmentService(MongoDbContext db)
    {
        _collection = db.GetCollection<Equipment>(CollectionName);

        // Compound index: active items sorted by SortOrder then CreatedAt covers
        // both the public filter-pill query (active=true) and the admin list.
        var keys = Builders<Equipment>.IndexKeys
            .Ascending(e => e.IsActive)
            .Ascending(e => e.SortOrder)
            .Ascending(e => e.CreatedAt);
        _collection.Indexes.CreateOne(new CreateIndexModel<Equipment>(keys,
            new CreateIndexOptions { Name = "ix_active_sort_created" }));
    }

    // ── Admin CRUD ────────────────────────────────────────────────────────────

    public async Task<List<Equipment>> GetAllAsync(CancellationToken ct = default)
    {
        return await _collection
            .Find(FilterDefinition<Equipment>.Empty)
            .SortBy(e => e.SortOrder)
            .ThenBy(e => e.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task<Equipment?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        return await _collection
            .Find(e => e.Id == id)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<Equipment> CreateAsync(Equipment item, CancellationToken ct = default)
    {
        item.CreatedAt = DateTime.UtcNow;
        item.UpdatedAt = null;
        await _collection.InsertOneAsync(item, cancellationToken: ct);
        return item;
    }

    public async Task<Equipment> UpdateAsync(string id, Equipment update, CancellationToken ct = default)
    {
        var existing = await GetByIdAsync(id, ct)
            ?? throw new KeyNotFoundException($"Equipment '{id}' not found.");

        update.Id = existing.Id;
        update.CreatedAt = existing.CreatedAt;
        update.UpdatedAt = DateTime.UtcNow;

        // Preserve the image URL if the caller didn't explicitly send one —
        // prevents an accidental image wipe when the form saves without re-uploading.
        if (string.IsNullOrWhiteSpace(update.ImageUrl))
            update.ImageUrl = existing.ImageUrl;

        await _collection.ReplaceOneAsync(e => e.Id == id, update, cancellationToken: ct);
        return update;
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        await _collection.DeleteOneAsync(e => e.Id == id, ct);
    }

    // ── Image helpers ─────────────────────────────────────────────────────────

    public async Task UpdateImageUrlAsync(string id, string? url, CancellationToken ct = default)
    {
        var update = Builders<Equipment>.Update
            .Set(e => e.ImageUrl, url)
            .Set(e => e.UpdatedAt, DateTime.UtcNow);
        await _collection.UpdateOneAsync(e => e.Id == id, update, cancellationToken: ct);
    }

    // ── Public-facing ─────────────────────────────────────────────────────────

    public async Task<List<Equipment>> GetActiveAsync(CancellationToken ct = default)
    {
        return await _collection
            .Find(e => e.IsActive)
            .SortBy(e => e.SortOrder)
            .ThenBy(e => e.CreatedAt)
            .ToListAsync(ct);
    }
}
