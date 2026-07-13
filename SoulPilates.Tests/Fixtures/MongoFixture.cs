using DotNet.Testcontainers.Builders;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using SoulPilates.Core.Configuration;
using SoulPilates.Infrastructure.Data;
using Testcontainers.MongoDb;

namespace SoulPilates.Tests.Fixtures;

/// <summary>
/// Spins up a real MongoDB container for the test class lifetime so we exercise the same driver,
/// indexes, and concurrency semantics that production uses. Honours <c>MONGO_TEST_URI</c> for CI
/// environments that already provide a Mongo instance — the Testcontainers path is the dev default.
/// </summary>
public sealed class MongoFixture : IAsyncLifetime
{
    private MongoDbContainer? _container;
    public string ConnectionString { get; private set; } = string.Empty;
    public MongoDbContext Context { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var preset = Environment.GetEnvironmentVariable("MONGO_TEST_URI");
        if (!string.IsNullOrWhiteSpace(preset))
        {
            ConnectionString = preset;
        }
        else
        {
            _container = new MongoDbBuilder()
                .WithImage("mongo:7.0")
                .Build();
            await _container.StartAsync();
            ConnectionString = _container.GetConnectionString();
        }

        // Use a unique database per test class to avoid collision when multiple fixtures run in parallel.
        var dbName = $"soulpilates_test_{Guid.NewGuid():N}";

        var settings = Options.Create(new MongoDbSettings
        {
            ConnectionString = ConnectionString,
            DatabaseName = dbName
        });
        Context = new MongoDbContext(settings);
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
