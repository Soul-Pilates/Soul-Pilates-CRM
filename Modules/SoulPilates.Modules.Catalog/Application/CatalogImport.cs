using MongoDB.Driver;
using SoulPilates.Modules.Catalog.Contracts;

namespace SoulPilates.Modules.Catalog.Application;

internal sealed class CatalogImport(IMongoDatabase db) : ICatalogImport
{
    private readonly IMongoCollection<Product> _products = db.GetCollection<Product>("Products");
    private readonly IMongoCollection<MerchandiseSku> _skus = db.GetCollection<MerchandiseSku>("MerchandiseSkus");

    public Task InsertProductAsync(Product item, CancellationToken ct) =>
        _products.InsertOneAsync(item, cancellationToken: ct);

    public Task InsertMerchandiseSkuAsync(MerchandiseSku item, CancellationToken ct) =>
        _skus.InsertOneAsync(item, cancellationToken: ct);

    public Task<long> CountProductsAsync(CancellationToken ct) =>
        _products.CountDocumentsAsync(_ => true, cancellationToken: ct);

    public Task<List<Product>> ListProductsAsync(CancellationToken ct) =>
        _products.Find(_ => true).ToListAsync(ct);

    public Task<List<Product>> ListMerchandiseAsync(CancellationToken ct) =>
        _products.Find(p => p.Type == "MERCHANDISE").ToListAsync(ct);

    public Task<Product?> FindMerchandiseAsync(string name, CancellationToken ct) =>
        _products.Find(p => p.Name == name && p.Type == "MERCHANDISE").FirstOrDefaultAsync(ct)!;

    public Task<bool> HasSkuAsync(string productId, CancellationToken ct) =>
        _skus.Find(s => s.ProductId == productId).AnyAsync(ct);
}
