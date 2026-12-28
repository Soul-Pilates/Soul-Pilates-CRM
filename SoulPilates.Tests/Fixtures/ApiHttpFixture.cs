using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Bson;
using SoulPilates.API.Middleware;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Tests.Fixtures;

// Use [Collection("API host")] on consumers. Serilog bootstrap is process-wide.
// Run the real HTTP pipeline with a test database and no background jobs.
public abstract class ApiHttpFixture : IAsyncLifetime
{
    private readonly MongoFixture _mongo = new();
    private readonly string _secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    protected WebApplicationFactory<UnhandledExceptionMiddleware> _app = null!;
    public MongoDbContext Db => _mongo.Context;

    public async Task InitializeAsync()
    {
        await _mongo.InitializeAsync();
        _app = new WebApplicationFactory<UnhandledExceptionMiddleware>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing")
                .UseSetting("CorsSettings:AllowedOrigins:0", "https://studio.test")
                .UseSetting("SentrySettings:Dsn", "")
                .UseSetting("JwtSettings:Secret", _secret)
                .UseSetting("MongoDbSettings:ConnectionString", _mongo.ConnectionString)
                .UseSetting("MongoDbSettings:DatabaseName", Db.Database.DatabaseNamespace.DatabaseName);
            builder.ConfigureServices(services =>
            {
                foreach (var worker in services.Where(d => d.ServiceType == typeof(IHostedService)
                    && d.ImplementationType?.Assembly.GetName().Name?.StartsWith("SoulPilates.") == true).ToArray())
                    services.Remove(worker);
                services.RemoveAll<MongoDbContext>();
                services.AddSingleton(Db);
                ConfigureTestServices(services);
            });
        });
    }

    protected abstract void ConfigureTestServices(IServiceCollection services);

    public HttpClient Client(string? role = null, string? id = null)
    {
        var client = _app.CreateClient();
        if (role == null) return client;
        id ??= ObjectId.GenerateNewId().ToString();
        var accountId = role == "Customer" ? ObjectId.GenerateNewId().ToString() : id;
        var claims = new List<Claim> { new(ClaimTypes.Role, role), new(ClaimTypes.NameIdentifier, accountId) };
        if (role == "Customer") claims.Add(new Claim("clientId", id));
        var token = new JwtSecurityToken(claims: claims, expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.ASCII.GetBytes(_secret)), SecurityAlgorithms.HmacSha256));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        return client;
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _mongo.DisposeAsync();
    }
}
