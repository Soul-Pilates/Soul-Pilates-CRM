namespace SoulPilates.Modules.Catalog.Contracts;

public interface ICatalogImport
{
    Task InsertProductAsync(Product item, CancellationToken ct);
    Task InsertMerchandiseSkuAsync(MerchandiseSku item, CancellationToken ct);
    Task<long> CountProductsAsync(CancellationToken ct);
    Task<List<Product>> ListProductsAsync(CancellationToken ct);
    Task<List<Product>> ListMerchandiseAsync(CancellationToken ct);
    Task<Product?> FindMerchandiseAsync(string name, CancellationToken ct);
    Task<bool> HasSkuAsync(string productId, CancellationToken ct);
}
