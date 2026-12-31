using MongoDB.Driver;
using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.Clients.Application;
using SoulPilates.Modules.Clients.Contracts;

namespace SoulPilates.Modules.Clients;

public static class ClientsModule
{
    public static IServiceCollection AddClientsModule(this IServiceCollection services)
    {
        services.AddScoped<IClientService, ClientService>();
        services.AddScoped<IClientDirectory, ClientDirectory>();
        services.AddControllers().AddApplicationPart(typeof(ClientsModule).Assembly);
        services.AddScoped<IEmailClients, EmailClients>();
        return services;
    }

    // CLI only. Importing historical rows must not start API workers or trigger live workflows.
    public static IClientsImport CreateImport(IMongoDatabase db) => new ClientsImport(db);
}
