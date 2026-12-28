using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace SoulPilates.Persistence.MongoDB;

public static class DependencyInjection
{
    public static IServiceCollection AddMongoPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<MongoDbSettings>(configuration.GetSection(nameof(MongoDbSettings)));
        services.AddSingleton<MongoDbContext>();
        services.AddSingleton(sp => sp.GetRequiredService<MongoDbContext>().Database);
        return services;
    }
}
