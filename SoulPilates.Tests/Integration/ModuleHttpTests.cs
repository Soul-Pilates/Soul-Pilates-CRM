using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MongoDB.Bson;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Integration;

[Collection("API host")]
public sealed class ModuleHttpTests(MediaHttpFixture fixture) : IClassFixture<MediaHttpFixture>
{
    private static string Id() => ObjectId.GenerateNewId().ToString();

    [Fact]
    public async Task Anonymous_promo_preview_redacts_missing_and_inactive_codes()
    {
        using var guest = fixture.Client();
        var inactive = Id().ToUpperInvariant();
        await fixture.Db.GetCollection<Promotion>("Promotions").InsertOneAsync(new Promotion
        {
            Code = inactive, IsActive = false, Type = "FIXED_OFF", Value = 10_000m
        });
        foreach (var code in new[] { inactive, Id() })
        {
            var response = await guest.PostAsJsonAsync("/api/promotions/preview",
                new { code, subtotalVnd = 500_000m, productTypes = new[] { "PACKAGE" } });
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<PromoPreviewResult>();
            Assert.Equal(new PromoPreviewResult(false, "This code can't be used on this cart.", null, 0, null), result);
        }
    }

    [Theory]
    [InlineData("/api/settings")]
    [InlineData("/api/stock-receipts")]
    [InlineData("/api/merchandise/skus")]
    [InlineData("/api/studio-rentals/config")]
    [InlineData("/api/studio-rentals/blueprints")]
    [InlineData("/api/admin/audit-log")]
    public async Task Admin_routes_require_authentication_and_resolve_dependencies(string path)
    {
        using var guest = fixture.Client();
        using var admin = fixture.Client("Admin");
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Rental_dashboard_joins_credits_product_names_and_partial_payments()
    {
        var db = fixture.Db;
        var staffId = Id();
        var clientId = Id();
        var productId = Id();
        var invoiceId = Id();
        var lineId = Id();
        var packageId = Id();
        await db.GetCollection<Staff>("Staff").InsertOneAsync(new Staff
        {
            Id = staffId, Name = "Alex", Role = "FREELANCE", StudioRentalClientId = clientId
        });
        await db.GetCollection<Product>("Products").InsertOneAsync(new Product
        {
            Id = productId, Name = "Studio pass", Type = "FREELANCE_PACKAGE"
        });
        await db.GetCollection<ClientPackage>("ClientPackages").InsertOneAsync(new ClientPackage
        {
            Id = packageId, ClientId = clientId, InvoiceLineId = lineId, TotalCredits = 5,
            CreditsRemaining = 2, Status = "LOW_BALANCE", ActivationDate = DateTime.UtcNow
        });
        await db.GetCollection<Invoice>("Invoices").InsertOneAsync(new Invoice
        {
            Id = invoiceId, ClientId = clientId, InvoiceNumber = "R-01", TotalNet = 300, Status = "PARTIAL",
            Lines = [new InvoiceLine { Id = lineId, InvoiceId = invoiceId, ProductId = productId }]
        });
        await db.GetCollection<Payment>("Payments").InsertOneAsync(new Payment { InvoiceId = invoiceId, AmountPaid = 80 });
        await db.GetCollection<CalendarSession>("CalendarSessions").InsertOneAsync(new CalendarSession
        {
            IsFreelance = true, FreelanceStaffId = staffId, FreelancePackageId = packageId,
            FreelanceInvoiceId = invoiceId, StartTime = DateTime.UtcNow, EndTime = DateTime.UtcNow.AddHours(1)
        });
        using var client = fixture.Client("Receptionist");
        var dashboard = await client.GetFromJsonAsync<JsonElement>("/api/studio-rentals/dashboard?search=alex&classLimit=0");
        Assert.Equal(2, dashboard.GetProperty("totalCreditsRemaining").GetInt32());
        var instructor = Assert.Single(dashboard.GetProperty("instructors").EnumerateArray());
        Assert.Equal(1, instructor.GetProperty("classesRunCount").GetInt32());
        Assert.Equal("Studio pass", instructor.GetProperty("packages")[0].GetProperty("productName").GetString());
        var session = Assert.Single(dashboard.GetProperty("classes").EnumerateArray());
        Assert.Equal("Studio pass", session.GetProperty("packageName").GetString());
        Assert.Equal(clientId, session.GetProperty("linkedClientId").GetString());
        Assert.Equal("CREDITS", session.GetProperty("billingMode").GetString());
        Assert.Equal(220m, session.GetProperty("balanceDue").GetDecimal());
    }

    [Fact]
    public async Task Giveaway_decrements_stock_and_writes_admin_audit_timeline()
    {
        var sku = new MerchandiseSku { Id = Id(), ProductId = Id(), StockQuantity = 5, VariantSize = "M" };
        await fixture.Db.GetCollection<MerchandiseSku>("MerchandiseSkus").InsertOneAsync(sku);
        using var receptionist = fixture.Client("Receptionist");
        using var admin = fixture.Client("Admin");
        var giveaway = await receptionist.PostAsync($"/api/merchandise/skus/{sku.Id}/giveaway?qty=2", null);
        giveaway.EnsureSuccessStatusCode();
        Assert.Equal(3, (await giveaway.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("stockQuantity").GetInt32());
        var path = $"/api/admin/audit-log/entity/MerchandiseSku/{sku.Id}";
        Assert.Equal(HttpStatusCode.Forbidden, (await receptionist.GetAsync(path)).StatusCode);
        var timeline = await admin.GetFromJsonAsync<JsonElement[]>(path);
        Assert.Equal("GIVEAWAY", Assert.Single(timeline!).GetProperty("action").GetString());
    }

    [Fact]
    public async Task Public_catalog_excludes_soft_deleted_packages()
    {
        using var admin = fixture.Client("Admin");
        using var guest = fixture.Client();
        var result = await admin.PostAsJsonAsync("/api/product", new { name = "Trial", type = "PACKAGE", credits = 3, basePrice = 300 });
        result.EnsureSuccessStatusCode();
        var id = (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();
        const string path = "/api/products/packages";
        var packages = await guest.GetFromJsonAsync<JsonElement[]>(path);
        Assert.Equal(100m, Assert.Single(packages!, p => p.GetProperty("id").GetString() == id).GetProperty("pricePerClass").GetDecimal());
        (await admin.DeleteAsync($"/api/product/{id}")).EnsureSuccessStatusCode();
        Assert.DoesNotContain((await guest.GetFromJsonAsync<JsonElement[]>(path))!, p => p.GetProperty("id").GetString() == id);
    }

    [Theory]
    [InlineData("class-image")]
    [InlineData("instructor-photo")]
    public async Task Media_rejects_missing_records_without_writing_storage(string resource)
    {
        using var admin = fixture.Client("Admin");
        var response = await admin.DeleteAsync($"/api/media/{resource}/{Id()}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(fixture.Keys);
    }
}
