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
}
