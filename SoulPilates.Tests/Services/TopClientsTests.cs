using FluentAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Configuration;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Services;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P3-S03 — `IAnalyticsService.GetTopClientsAsync`. Asserts the contract that
/// the `/admin/analytics` Top Clients side-by-side tables consume:
/// PAID-only revenue, top-N truncation, with-package partition, and
/// anonymous-invoice exclusion.
///
/// <para>
/// Range: 2026-04-01 inclusive → 2026-05-01 exclusive (April 2026). All seeded
/// invoices anchor to mid-month so window-boundary edges aren't accidentally
/// the focus of these tests (those live in <c>AnalyticsServiceTests</c>'s
/// week-window case).
/// </para>
/// </summary>
[Collection("Mongo")]
public class TopClientsTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private AnalyticsService _analytics = null!;
    private IMongoCollection<Invoice> _invoices = null!;
    private IMongoCollection<Client> _clients = null!;
    private IMongoCollection<Product> _products = null!;

    private static readonly AnalyticsRangeQuery AprilWindow = new()
    {
        StartDate = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
        EndDate = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc),
    };

    public TopClientsTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"top_clients_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _analytics = new AnalyticsService(_ctx);

        _invoices = _ctx.GetCollection<Invoice>("Invoices");
        _clients = _ctx.GetCollection<Client>("Clients");
        _products = _ctx.GetCollection<Product>("Products");
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── Helpers ──────────────────────────────────────────────────────────

    /// <summary>Generate a fresh ObjectId-shaped string for use as an entity id.</summary>
    private static string NewId() => ObjectId.GenerateNewId().ToString();

    private async Task<string> SeedClientAsync(string fullName, string? country = "Vietnam")
    {
        var id = NewId();
        await _clients.InsertOneAsync(new Client
        {
            Id = id,
            FullName = fullName,
            CountryOfOrigin = country,
        });
        return id;
    }

    private async Task<string> SeedProductAsync(string name, string type)
    {
        var id = NewId();
        await _products.InsertOneAsync(new Product
        {
            Id = id,
            Name = name,
            Type = type,
            BasePrice = 100_000m,
        });
        return id;
    }

    private Task SeedInvoiceAsync(
        string clientId,
        DateTime issueDate,
        decimal totalNet,
        IEnumerable<(string productId, decimal lineTotal)>? lines = null,
        string status = "PAID")
        => _invoices.InsertOneAsync(new Invoice
        {
            InvoiceNumber = $"INV-{Guid.NewGuid():N}",
            ClientId = clientId,
            IssueDate = issueDate,
            TotalGross = totalNet,
            TotalNet = totalNet,
            Status = status,
            Lines = (lines ?? Array.Empty<(string, decimal)>())
                .Select(l => new InvoiceLine
                {
                    ProductId = l.productId,
                    Quantity = 1,
                    UnitPrice = l.lineTotal,
                    LineTotal = l.lineTotal,
                })
                .ToList(),
        });

    // ── Tests ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Empty_db_returns_empty_list()
    {
        var rows = await _analytics.GetTopClientsAsync(AprilWindow);
        rows.Should().BeEmpty();
    }

    [Fact]
    public async Task Ranks_by_total_net_descending_and_truncates_to_top_n()
    {
        var alice = await SeedClientAsync("Alice");
        var bob = await SeedClientAsync("Bob");
        var carol = await SeedClientAsync("Carol");

        // Alice: 30M + 20M = 50M (rank 2)
        await SeedInvoiceAsync(alice, new DateTime(2026, 4, 5, 12, 0, 0, DateTimeKind.Utc), 30_000_000m);
        await SeedInvoiceAsync(alice, new DateTime(2026, 4, 20, 12, 0, 0, DateTimeKind.Utc), 20_000_000m);
        // Bob: 80M (rank 1)
        await SeedInvoiceAsync(bob, new DateTime(2026, 4, 12, 12, 0, 0, DateTimeKind.Utc), 80_000_000m);
        // Carol: 10M (rank 3)
        await SeedInvoiceAsync(carol, new DateTime(2026, 4, 25, 12, 0, 0, DateTimeKind.Utc), 10_000_000m);
        // Out-of-window invoice for Alice — must NOT inflate her ranking.
        await SeedInvoiceAsync(alice, new DateTime(2026, 3, 28, 12, 0, 0, DateTimeKind.Utc), 9_999_999_999m);

        // top = 2 → only Bob and Alice should come back.
        var rows = await _analytics.GetTopClientsAsync(AprilWindow, top: 2);

        rows.Should().HaveCount(2);
        rows[0].FullName.Should().Be("Bob");
        rows[0].RevenueVnd.Should().Be(80_000_000m);
        rows[0].InvoiceCount.Should().Be(1);
        rows[1].FullName.Should().Be("Alice");
        rows[1].RevenueVnd.Should().Be(50_000_000m);
        rows[1].InvoiceCount.Should().Be(2);
    }

    [Fact]
    public async Task HasPackagePurchase_is_true_iff_any_line_resolves_to_package_product()
    {
        var packageProduct = await SeedProductAsync("Group 12 Pack", "PACKAGE");
        var singleProduct = await SeedProductAsync("Drop-in", "MERCHANDISE"); // V2: was SINGLE_CLASS

        var alice = await SeedClientAsync("Alice");
        var bob = await SeedClientAsync("Bob");

        // Alice bought a package + a merch item → with-packages.
        await SeedInvoiceAsync(alice, new DateTime(2026, 4, 5, 12, 0, 0, DateTimeKind.Utc), 12_000_000m,
            lines: new[] { (packageProduct, 12_000_000m) });
        await SeedInvoiceAsync(alice, new DateTime(2026, 4, 20, 12, 0, 0, DateTimeKind.Utc), 500_000m,
            lines: new[] { (singleProduct, 500_000m) });
        // Bob bought only merch → without-packages.
        await SeedInvoiceAsync(bob, new DateTime(2026, 4, 10, 12, 0, 0, DateTimeKind.Utc), 800_000m,
            lines: new[] { (singleProduct, 800_000m) });

        var rows = await _analytics.GetTopClientsAsync(AprilWindow);

        rows.Should().HaveCount(2);
        var aliceRow = rows.Single(r => r.FullName == "Alice");
        aliceRow.HasPackagePurchase.Should().BeTrue();
        var bobRow = rows.Single(r => r.FullName == "Bob");
        bobRow.HasPackagePurchase.Should().BeFalse();
    }

    [Fact]
    public async Task Anonymous_invoices_are_excluded_from_ranking()
    {
        var alice = await SeedClientAsync("Alice");

        // A real client with a small invoice.
        await SeedInvoiceAsync(alice, new DateTime(2026, 4, 5, 12, 0, 0, DateTimeKind.Utc), 1_000_000m);
        // The realistic anonymous-invoice shape: ClientId == 24-zero ObjectId.
        // (Empty-string ClientId can't round-trip through Mongo because
        // Invoice.ClientId is decorated [BsonRepresentation(BsonType.ObjectId)]
        // — the parser rejects empty strings. The service still defends against
        // the empty-string case for non-Mongo callers, but no Mongo-persisted
        // row can take that shape.)
        await SeedInvoiceAsync("000000000000000000000000",
            new DateTime(2026, 4, 15, 12, 0, 0, DateTimeKind.Utc), 7_000_000m);

        var rows = await _analytics.GetTopClientsAsync(AprilWindow);

        rows.Should().ContainSingle(r => r.FullName == "Alice");
        rows.Should().NotContain(r => r.ClientId == "000000000000000000000000");
    }
}
