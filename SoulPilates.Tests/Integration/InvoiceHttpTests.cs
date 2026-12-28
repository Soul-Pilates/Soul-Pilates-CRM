using System.Net;
using System.Net.Http.Json;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Entities;

namespace SoulPilates.Tests.Integration;

[Collection("API host")]
public sealed class InvoiceHttpTests(PeopleHttpFixture fixture) : IClassFixture<PeopleHttpFixture>
{
    private static string Id() => ObjectId.GenerateNewId().ToString();
    private IMongoCollection<T> Rows<T>(string name) => fixture.Db.GetCollection<T>(name);

    private async Task<Invoice> CreateAsync(HttpClient admin, bool package = false, string? attendanceId = null)
    {
        var clientId = Id();
        var productId = Id();
        await Rows<Client>("Clients").InsertOneAsync(new Client { Id = clientId, FullName = "Test member" });
        await Rows<Product>("Products").InsertOneAsync(new Product
        {
            Id = productId, Name = "Group", Type = package ? "PACKAGE" : "CLASS", FormatRestriction = "GROUP",
            Credits = 5, IncludesFreePrivateClass = package, BasePrice = 100000
        });
        if (attendanceId != null)
            await Rows<Attendance>("Attendances").InsertOneAsync(new Attendance
            {
                Id = attendanceId, ClientId = clientId, PaymentMethod = "PAY_AT_STUDIO"
            });

        var response = await admin.PostAsJsonAsync("/api/invoice", new
        {
            clientId, lines = new[] { new { productId, quantity = 2, unitPrice = 100000, attendanceId } }
        });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var invoice = await response.Content.ReadFromJsonAsync<Invoice>();
        Assert.Equal(200000m, invoice!.TotalNet);
        Assert.Equal("UNPAID", invoice.Status);
        return invoice;
    }

    [Fact]
    public async Task Split_tenders_grant_one_wallet_and_one_bonus_per_unit_only_once()
    {
        using var admin = fixture.Client("Admin");
        var invoice = await CreateAsync(admin, package: true);
        var url = $"/api/invoice/{invoice.Id}/payment";
        var split = new
        {
            amountPaid = 200000,
            paymentSplits = new[] { new { method = "CASH", amount = 75000 }, new { method = "BANK_TRANSFER", amount = 125000 } }
        };
        var result = await admin.PostAsJsonAsync(url, split);
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(url, split)).StatusCode);

        var wallets = await Rows<ClientPackage>("ClientPackages").Find(p => p.ClientId == invoice.ClientId).ToListAsync();
        Assert.Equal(4, wallets.Count);
        Assert.Equal(2, wallets.Count(p => p.Format == "GROUP" && p.CreditsRemaining == 5));
        Assert.Equal(2, wallets.Count(p => p.Format == "PRIVATE" && p.CreditsRemaining == 1));
        Assert.All(wallets, p => Assert.Equal(20000m, p.FractionalValuePerClass));
        var ledger = await Rows<Payment>("Payments").Find(p => p.InvoiceId == invoice.Id).ToListAsync();
        Assert.Equal(2, ledger.Count);
        Assert.Equal(200000m, ledger.Sum(p => p.AmountPaid));
        var persisted = await Rows<Invoice>("Invoices").Find(i => i.Id == invoice.Id).SingleAsync();
        Assert.Equal("PAID", persisted.Status);
    }

    [Fact]
    public async Task Refund_is_admin_only_and_updates_booking_and_client_value()
    {
        using var admin = fixture.Client("Admin");
        using var cashier = fixture.Client("Receptionist");
        var attendanceId = Id();
        var invoice = await CreateAsync(admin, attendanceId: attendanceId);
        var url = $"/api/invoice/{invoice.Id}";
        (await cashier.PostAsJsonAsync(url + "/payment", new { amountPaid = 200000 })).EnsureSuccessStatusCode();
        var refund = new { amount = 70000, refundMethod = "CASH", reason = "Partial refund" };
        Assert.Equal(HttpStatusCode.Forbidden, (await cashier.PostAsJsonAsync(url + "/refund", refund)).StatusCode);
        (await admin.PostAsJsonAsync(url + "/refund", refund)).EnsureSuccessStatusCode();
        var booking = await Rows<Attendance>("Attendances").Find(a => a.Id == attendanceId).SingleAsync();
        Assert.Equal(130000m, booking.AmountPaid);
        Assert.Equal(70000m, booking.AmountDueAtStudio);
        var client = await Rows<Client>("Clients").Find(c => c.Id == invoice.ClientId).SingleAsync();
        Assert.Equal(130000m, client.LifetimeValue);
        var ledger = await Rows<Payment>("Payments").Find(p => p.InvoiceId == invoice.Id).ToListAsync();
        Assert.Equal(130000m, ledger.Sum(p => p.AmountPaid));
    }

    [Fact]
    public async Task Voiding_a_partial_cash_sale_reverses_payments_and_client_value()
    {
        using var admin = fixture.Client("Admin");
        var invoice = await CreateAsync(admin);
        var url = $"/api/invoice/{invoice.Id}";
        (await admin.PostAsJsonAsync(url + "/payment", new { amountPaid = 50000 })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync(url + "/void", new { reason = "Duplicate sale" })).EnsureSuccessStatusCode();
        var persisted = await Rows<Invoice>("Invoices").Find(i => i.Id == invoice.Id).SingleAsync();
        Assert.Equal("VOIDED", persisted.Status);
        Assert.False(await Rows<Payment>("Payments").Find(p => p.InvoiceId == invoice.Id).AnyAsync());
        Assert.Equal(0m, (await Rows<Client>("Clients").Find(c => c.Id == invoice.ClientId).SingleAsync()).LifetimeValue);
    }

    [Fact]
    public async Task Concurrent_cash_collections_cannot_overpay_or_grant_the_same_package_twice()
    {
        using var admin = fixture.Client("Admin");
        var invoice = await CreateAsync(admin, package: true);
        var url = $"/api/invoice/{invoice.Id}/payment";
        var requests = Enumerable.Range(0, 2).Select(_ => admin.PostAsJsonAsync(url, new { amountPaid = 200000 }));
        var responses = await Task.WhenAll(requests);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        var payment = await Rows<Payment>("Payments").Find(p => p.InvoiceId == invoice.Id).SingleAsync();
        Assert.Equal(200000m, payment.AmountPaid);
        Assert.Equal(4L, await Rows<ClientPackage>("ClientPackages").CountDocumentsAsync(p => p.ClientId == invoice.ClientId));
        Assert.False(await Rows<BsonDocument>("PaymentLocks").Find(x => x["_id"] == "invoice:" + invoice.Id).AnyAsync());
    }
}
