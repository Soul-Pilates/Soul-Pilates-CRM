using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Entities;

namespace SoulPilates.Tests.Integration;

[Collection("API host")]
public sealed class OutreachHttpTests(PeopleHttpFixture fixture) : IClassFixture<PeopleHttpFixture>
{
    private static string Id() => ObjectId.GenerateNewId().ToString();
    private IMongoCollection<T> Rows<T>(string name) => fixture.Db.GetCollection<T>(name);

    [Fact]
    public async Task LastVoucherCanOnlyBeRedeemedOnceAndLinksTheInvoice()
    {
        using var desk = fixture.Client("Receptionist");
        const string path = "/api/voucher-batches";
        var created = await desk.PostAsJsonAsync(path, new { partnerId = Id(), quantity = 1, redeemedCount = 8 });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var batch = (await created.Content.ReadFromJsonAsync<VoucherBatch>())!;
        Assert.Equal(0, batch.RedeemedCount);
        var invoice = new Invoice { Id = Id(), ClientId = Id(), InvoiceNumber = "VOUCHER-1" };
        await Rows<Invoice>("Invoices").InsertOneAsync(invoice);
        var request = new { batchId = batch.Id, invoiceId = invoice.Id, invoice.ClientId, discountApplied = 50000 };
        var responses = await Task.WhenAll(desk.PostAsJsonAsync($"{path}/redeem", request),
            desk.PostAsJsonAsync($"{path}/redeem", request));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        var redemption = await Rows<VoucherRedemption>("VoucherRedemptions").Find(r => r.InvoiceId == invoice.Id).SingleAsync();
        var updated = await Rows<Invoice>("Invoices").Find(i => i.Id == invoice.Id).SingleAsync();
        Assert.Equal(redemption.Id, updated.VoucherRedemptionId);
        Assert.Equal(1, (await Rows<VoucherBatch>("VoucherBatches").Find(b => b.Id == batch.Id).SingleAsync()).RedeemedCount);
    }

    [Fact]
    public async Task SignupSourcesUseHalfOpenWindowAndRequireReportingAccess()
    {
        var start = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await Rows<CustomerAccount>("CustomerAccounts").InsertManyAsync([
            new CustomerAccount { Id = Id(), CreatedAt = start, ReferralSource = "Friend" },
            new CustomerAccount { Id = Id(), CreatedAt = start.AddMonths(1), ReferralSource = "Website" }
        ]);
        const string path = "/api/track/visitors/signup-sources?start=2025-01-01&end=2025-02-01";
        using var desk = fixture.Client("Receptionist");
        Assert.Equal(HttpStatusCode.Forbidden, (await desk.GetAsync(path)).StatusCode);
        using var accountant = fixture.Client("Accountant");
        var row = Assert.Single((await accountant.GetFromJsonAsync<JsonElement[]>(path))!);
        Assert.Equal("Friend", row.GetProperty("label").GetString());
        Assert.Equal(100, row.GetProperty("percentage").GetDouble());
    }

    [Fact]
    public async Task PreferencesApplyOnlyToSignedInUser()
    {
        var id = Id();
        await Rows<User>("Users").InsertOneAsync(new User { Id = id, Email = "test@example.org", Role = "Admin" });
        using var client = fixture.Client("Admin", id);
        const string path = "/api/push/preferences";
        var initial = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.True(initial.GetProperty("enabled").GetBoolean());
        var other = Id();
        var result = await client.PutAsJsonAsync(path, new
        {
            userId = other, enabled = false, emailFallbackEnabled = false, categoryOverrides = new { NewBooking = false }
        });
        Assert.Equal(HttpStatusCode.NoContent, result.StatusCode);
        var saved = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.False(saved.GetProperty("enabled").GetBoolean());
        Assert.False(saved.GetProperty("emailFallbackEnabled").GetBoolean());
        using var unknown = fixture.Client("Admin", other);
        Assert.Equal(HttpStatusCode.NotFound, (await unknown.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task UnsubscribeIsIdempotentAndDoesNotDiscloseTokenValidity()
    {
        var token = Id();
        await Rows<Client>("Clients").InsertOneAsync(new Client { FullName = "Mai", UnsubscribeToken = token });
        using var guest = fixture.Client();
        const string path = "/api/retention/unsubscribe?token=";
        var page = await guest.GetStringAsync(path + token);
        Assert.Equal(page, await guest.GetStringAsync(path + token));
        Assert.Equal(page, await guest.GetStringAsync(path + Id()));
        Assert.True((await Rows<Client>("Clients").Find(c => c.UnsubscribeToken == token).SingleAsync()).RetentionRemindersOptedOut);
    }

    [Fact]
    public async Task ReportUsesNetCollectionsAndBusinessExportIsAdminOnly()
    {
        var start = new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        var clientId = Id();
        await Rows<Client>("Clients").InsertOneAsync(new Client { Id = clientId, FullName = "Hoa" });
        var invoice = new Invoice
        {
            Id = Id(), ClientId = clientId, InvoiceNumber = "RPT-1", IssueDate = start, Status = "PAID",
            TotalNet = 1000000m, OnlineFeeAmount = 100000m
        };
        await Rows<Invoice>("Invoices").InsertOneAsync(invoice);
        foreach (var date in new[] { start, start.AddMonths(1) })
            await Rows<Payment>("Payments").InsertOneAsync(new Payment
            {
                InvoiceId = invoice.Id!, AmountPaid = 500000m, PaymentMethod = "CASH", PaymentDate = date
            });

        using var accountant = fixture.Client("Accountant");
        var rows = await accountant.GetFromJsonAsync<JsonElement[]>(
            "/api/analytics/top-clients?startDate=2025-02-01&endDate=2025-03-01");
        var row = Assert.Single(rows!);
        Assert.Equal(clientId, row.GetProperty("clientId").GetString());
        Assert.Equal(450000m, row.GetProperty("revenueVnd").GetDecimal());
        const string export = "/api/export/business?format=json";
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.GetAsync(export)).StatusCode);
        using var admin = fixture.Client("Admin");
        var file = await admin.GetAsync(export);
        file.EnsureSuccessStatusCode();
        Assert.Equal("application/json", file.Content.Headers.ContentType?.MediaType);
        Assert.Contains("RPT-1", await file.Content.ReadAsStringAsync());
    }
}
