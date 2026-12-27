using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.Catalog.Application;
using SoulPilates.Modules.Catalog.Contracts;

namespace SoulPilates.Modules.Catalog;

public static class CatalogModule
{
    public static IServiceCollection AddCatalogModule(this IServiceCollection services)
    {
        services.AddScoped<ProductService>();
        services.AddScoped<IProductService>(sp => sp.GetRequiredService<ProductService>());
        services.AddScoped<IProductNameQuery>(sp => sp.GetRequiredService<ProductService>());
        services.AddScoped<IMerchandiseSkuService, MerchandiseSkuService>();
        services.AddScoped<IStockReceiptService, StockReceiptService>();
        services.AddControllers().AddApplicationPart(typeof(CatalogModule).Assembly);
        return services;
    }
}
