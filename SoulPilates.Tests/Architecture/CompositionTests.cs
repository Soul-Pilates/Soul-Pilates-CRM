using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using SoulPilates.Modules.Billing;
using SoulPilates.Modules.Billing.Contracts;
using SoulPilates.Persistence.MongoDB;

namespace SoulPilates.Tests.Architecture;

public class CompositionTests
{
    [Fact]
    public void Billing_can_render_a_pdf_without_host_adapters()
    {
        using var provider = new ServiceCollection().AddBillingModule().BuildServiceProvider();
        using var scope = provider.CreateScope();
        var renderer = scope.ServiceProvider.GetRequiredService<IReceiptRenderer>();
        var pdf = renderer.Render(new InvoiceReceiptModel
        {
            InvoiceNumber = "TEST-001",
            IssueDate = new DateTime(2026, 1, 1),
            Lines = [new InvoiceReceiptLine { Description = "Pilates", Quantity = 1 }]
        });
        Assert.True(pdf.AsSpan().StartsWith("%PDF-"u8));
    }

    [Fact]
    public void Mongo_registration_shares_the_configured_database_across_scopes()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MongoDbSettings:ConnectionString"] = "mongodb://127.0.0.1:27017",
            ["MongoDbSettings:DatabaseName"] = "phase9_test"
        }).Build();
        using var provider = new ServiceCollection().AddMongoPersistence(configuration).BuildServiceProvider();
        using var scope = provider.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<IMongoDatabase>();
        Assert.Equal("phase9_test", database.DatabaseNamespace.DatabaseName);
        Assert.Same(provider.GetRequiredService<MongoDbContext>().Database, database);
    }
}
