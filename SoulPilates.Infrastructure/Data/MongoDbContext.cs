using Microsoft.Extensions.Options;
using MongoDB.Driver;
using SoulPilates.Core.Configuration;

namespace SoulPilates.Infrastructure.Data;

public class MongoDbContext
{
    private readonly IMongoDatabase _database;

    public MongoDbContext(IOptions<MongoDbSettings> settings)
    {
        var client = new MongoClient(settings.Value.ConnectionString);
        _database = client.GetDatabase(settings.Value.DatabaseName);
    }

    /// <summary>
    /// Exposes the raw <see cref="IMongoDatabase"/> for admin operations
    /// (e.g. listing/dropping collections during migration wipe).
    /// </summary>
    public IMongoDatabase Database => _database;

    public IMongoCollection<T> GetCollection<T>(string name)
    {
        return _database.GetCollection<T>(name);
    }
}
