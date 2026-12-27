using MongoDB.Driver;
using SoulPilates.Modules.Equipment.Domain;
using SoulPilates.Modules.Equipment.Application;

namespace SoulPilates.Modules.Equipment.Infrastructure;

internal sealed class MongoEquipmentRepository : IEquipmentRepository
{
    private const string CollectionName = "Equipment";

    private readonly IMongoCollection<EquipmentItem> _collection;

    public MongoEquipmentRepository(IMongoDatabase db)
    {
        _collection = db.GetCollection<EquipmentItem>(CollectionName);

        // Compound index: active items sorted by SortOrder then CreatedAt covers
        // both the public filter-pill query (active=true) and the admin list.
        var keys = Builders<EquipmentItem>.IndexKeys
            .Ascending(e => e.IsActive)
            .Ascending(e => e.SortOrder)
            .Ascending(e => e.CreatedAt);
        _collection.Indexes.CreateOne(new CreateIndexModel<EquipmentItem>(keys,
            new CreateIndexOptions { Name = "ix_active_sort_created" }));
    }

    // ── Admin CRUD ────────────────────────────────────────────────────────────

    public async Task<List<EquipmentItem>> GetAllAsync(CancellationToken ct)
    {
        return await _collection
            .Find(FilterDefinition<EquipmentItem>.Empty)
            .SortBy(e => e.SortOrder)
            .ThenBy(e => e.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task<EquipmentItem?> GetByIdAsync(string id, CancellationToken ct)
    {
        return await _collection
            .Find(e => e.Id == id)
            .FirstOrDefaultAsync(ct);
    }

    public Task InsertAsync(EquipmentItem item, CancellationToken ct) =>
        _collection.InsertOneAsync(item, cancellationToken: ct);

    public Task ReplaceAsync(EquipmentItem item, CancellationToken ct) =>
        _collection.ReplaceOneAsync(e => e.Id == item.Id, item, cancellationToken: ct);

    public async Task DeleteAsync(string id, CancellationToken ct)
    {
        await _collection.DeleteOneAsync(e => e.Id == id, ct);
    }

    // ── Image helpers ─────────────────────────────────────────────────────────

    public async Task UpdateImageUrlAsync(string id, string? url, CancellationToken ct)
    {
        var update = Builders<EquipmentItem>.Update
            .Set(e => e.ImageUrl, url)
            .Set(e => e.UpdatedAt, DateTime.UtcNow);
        await _collection.UpdateOneAsync(e => e.Id == id, update, cancellationToken: ct);
    }

    // ── Public-facing ─────────────────────────────────────────────────────────

    public async Task<List<EquipmentItem>> GetActiveAsync(CancellationToken ct)
    {
        return await _collection
            .Find(e => e.IsActive)
            .SortBy(e => e.SortOrder)
            .ThenBy(e => e.CreatedAt)
            .ToListAsync(ct);
    }
}
