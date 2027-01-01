using System.Collections.Generic;
using System.Threading.Tasks;

namespace SoulPilates.Modules.Catalog.Contracts;

public interface IProductService
{
    Task<Product?> FindUpsellAsync(string id);
    Task<List<Product>> ListByIdsAsync(IEnumerable<string> ids, CancellationToken ct = default);
    Task<Product?> FindRentalProductAsync(string format);
    Task<IEnumerable<Product>> GetAllProductsAsync();
    Task<Product?> GetProductByIdAsync(string id);
    Task<Product> CreateProductAsync(Product product);
    Task UpdateProductAsync(string id, Product product);
    Task DeleteProductAsync(string id);
}

public interface IProductNameQuery
{
    Task<Dictionary<string, string>> GetNamesAsync(List<string> ids);
}
