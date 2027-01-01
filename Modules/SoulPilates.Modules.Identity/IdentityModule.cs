using MongoDB.Driver;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SoulPilates.Modules.Identity.Application;
using SoulPilates.Modules.Identity.Contracts;

namespace SoulPilates.Modules.Identity;

public static class IdentityModule
{
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IAuthorizationPolicyProvider, ModulePolicyProvider>();
        services.AddScoped<IAuthorizationHandler, ModuleAuthorizationHandler>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<ICustomerAuthService, CustomerAuthService>();
        services.AddScoped<IGoogleOAuthService, GoogleOAuthService>();
        services.Configure<GoogleAuthSettings>(configuration.GetSection("GoogleAuth"));
        services.AddScoped<IClientAccounts, ClientAccounts>();
        services.AddScoped<IStaffLogins, StaffLogins>();
        services.AddScoped<IUserProfiles, UserProfiles>();
        services.Configure<AdminSeedSettings>(configuration.GetSection("AdminSeed"));
        services.AddHostedService<UserStaffLinker>();
        services.AddHostedService<AdminSeederHostedService>();
        services.AddScoped<IRescheduleHistory, RescheduleHistory>();
        services.AddScoped<IRosterAccounts, RosterAccounts>();
        services.AddControllers().AddApplicationPart(typeof(IdentityModule).Assembly);
        services.AddScoped<ISignupSources, SignupSources>();
        services.AddScoped<INotificationUsers, NotificationUsers>();
        return services;
    }

    // CLI only. Importing historical rows must not start API workers or trigger live workflows.
    public static IIdentityImport CreateImport(IMongoDatabase db) => new IdentityImport(db);
}
