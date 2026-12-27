using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.Media.Infrastructure;
using SoulPilates.Modules.Media.Contracts;

namespace SoulPilates.Modules.Media;

public static class MediaModule
{
    public static IServiceCollection AddMediaModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<StorageSettings>(configuration.GetSection("StorageSettings"));
        services.AddSingleton<IMediaStorage, MediaStorageService>();
        services.AddControllers().AddApplicationPart(typeof(MediaModule).Assembly);
        return services;
    }
}
