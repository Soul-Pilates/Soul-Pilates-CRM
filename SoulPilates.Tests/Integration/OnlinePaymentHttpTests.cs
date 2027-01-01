using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SoulPilates.API.Middleware;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Integration;

// Exercise the real application routes, JWT middleware, Mongo serialization and DI.
// No credentials, background tasks or outbound provider calls are required.
public sealed class OnlinePaymentHttpFixture : ApiHttpFixture
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, (int Amount, string Status)> _bank = new();
    public void Transfer(long orderCode) => _bank[orderCode] = (_bank[orderCode].Amount, "PAID");

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        services.RemoveAll<SoulPilates.Modules.Payments.Contracts.ISePaySource>();
        services.PostConfigureAll<Microsoft.Extensions.Http.HttpClientFactoryOptions>(o =>
            o.HttpMessageHandlerBuilderActions.Add(h => h.PrimaryHandler = new OfflineHandler(this)));
    }

    // This test provider only accepts the known paths and signs a fixed schema
    // independently of the gateway's signature canonicalization.
    internal static object Signed(object data, string fields) => new
    {
        code = "00", success = true, data,
        signature = Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes("test-signing-value"), Encoding.UTF8.GetBytes(fields)))
    };

    public bool NextTransfer { get; set; }
    public string? BankCode { get; set; }
    public const string AccountId = "739ab090-0fea-4622-9d28-f24d63fa4301";
    private sealed class OfflineHandler(OnlinePaymentHttpFixture fixture) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            const string root = "https://api-merchant.payos.vn/v2/payment-requests";
            var url = request.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://userapi-sandbox.sepay.vn/v2/transactions?"))
            {
                Assert.Equal("Bearer test-api-token", request.Headers.Authorization?.ToString());
                Assert.Contains("bank_account_id=" + AccountId, url);
                var page1 = url.EndsWith("&page=1");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                    status = "success", meta = new { pagination = new { has_more = page1 } },
                    data = new[] { new { bank_account_id = AccountId, account_number = "00123",
                        id = page1 ? "18aab090-0fea-4622-9d28-f24d63fa4301" : fixture.NextTransfer ? "38aab090-0fea-4622-9d28-f24d63fa4301" : "28aab090-0fea-4622-9d28-f24d63fa4301",
                        amount_in = page1 ? 4000000 : 1234, reference_number = page1 ? "FT789" : fixture.NextTransfer ? "FT998" : "FT999",
                        code = fixture.BankCode } }
                }) };
            }
            object result;
            if (request.Method == HttpMethod.Post && url == root)
            {
                var body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
                var id = body.GetProperty("orderCode").GetInt64();
                var amount = body.GetProperty("amount").GetInt32();
                fixture._bank[id] = (amount, "PENDING");
                var link = $"link{id}";
                var checkout = $"https://pay.payos.vn/web/{link}";
                result = Signed(new { amount, orderCode = id, paymentLinkId = link, status = "PENDING", currency = "VND",
                    checkoutUrl = checkout, accountNumber = "00123", accountName = "Studio", bin = "970422",
                    description = $"SP{id}", qrCode = $"TEST{id}" },
                    $"accountName=Studio&accountNumber=00123&amount={amount}&bin=970422&checkoutUrl={checkout}" +
                    $"&currency=VND&description=SP{id}&orderCode={id}&paymentLinkId={link}&qrCode=TEST{id}&status=PENDING");
            }
            else if (url.StartsWith(root + "/", StringComparison.Ordinal))
            {
                var id = long.Parse(url[(root.Length + 1)..].Split('/')[0]);
                var reference = $"receipt{id}";
                var (amount, status) = fixture._bank[id];
                if (request.Method == HttpMethod.Post && url.EndsWith("/cancel") && status == "PENDING")
                    fixture._bank[id] = (amount, status = "CANCELLED");
                var paid = status == "PAID" ? amount : 0;
                var transactions = paid == 0 ? [] : new[] { new { amount, reference } };
                result = Signed(new { id = $"link{id}", orderCode = id, amount, amountPaid = paid, amountRemaining = amount - paid,
                        status, transactions },
                    $"amount={amount}&amountPaid={paid}&amountRemaining={amount-paid}&id=link{id}&orderCode={id}&status={status}&transactions=" +
                    JsonSerializer.Serialize(transactions));
            }
            else throw new InvalidOperationException("Unexpected outbound request in payment HTTP tests");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result) };
        }
    }

    public WebApplicationFactory<UnhandledExceptionMiddleware> WithSePay() =>
        _app.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddScoped<SoulPilates.Modules.Payments.Contracts.ISePaySource, SoulPilates.Modules.Payments.Application.SePaySettings>()));

}

[Collection("API host")]
public sealed class OnlinePaymentHttpTests(OnlinePaymentHttpFixture fixture) : IClassFixture<OnlinePaymentHttpFixture>
{
    private const string Config = "/api/settings/payos-keys";
    private const string Balance = "/api/payment/payos/balance";

    [Fact]
    public async Task SePay_signed_package_callback_grants_only_once()
    {
        await using var app = fixture.WithSePay();
        using var buyer = app.CreateClient();
        using var bank = app.CreateClient();
        using var admin = app.CreateClient();
        using var auth = fixture.Client("Admin");
        admin.DefaultRequestHeaders.Authorization = auth.DefaultRequestHeaders.Authorization;
        const string settings = "/api/settings/sepay";
        var input = new { enabled = true, bin = "970422", gateway = "MBBank", account = "00123",
            name = "TEST", prefix = "ST", secret = "test-secret", apiToken = "test-api-token",
            bankAccountId = OnlinePaymentHttpFixture.AccountId, sandbox = true };
        Assert.Equal(HttpStatusCode.Unauthorized, (await bank.GetAsync(settings)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(settings, input with { prefix = "ABCDEF" })).StatusCode);
        (await admin.PostAsJsonAsync(settings + "/preview", input with { prefix = "ABCDE" })).EnsureSuccessStatusCode();
        var saved = await admin.PostAsJsonAsync(settings, input);
        Assert.DoesNotContain(input.secret, await saved.EnsureSuccessStatusCode().Content.ReadAsStringAsync());
        var stored = await fixture.Db.GetCollection<BsonDocument>("SePaySettings").Find(_ => true).SingleAsync();
        Assert.NotEqual(input.secret, stored["Secret"].AsString);
        Assert.DoesNotContain(stored["Secret"].AsString, await admin.GetStringAsync(settings));
        Assert.NotEqual(input.apiToken, stored["ApiToken"].AsString);
        Assert.DoesNotContain(stored["ApiToken"].AsString, await admin.GetStringAsync(settings));
        var keep = input with { secret = "", apiToken = "" };
        (await admin.PostAsJsonAsync(settings + "/preview", keep)).EnsureSuccessStatusCode();
        var customer = ObjectId.GenerateNewId().ToString();
        using var identity = fixture.Client("Customer", customer);
        buyer.DefaultRequestHeaders.Authorization = identity.DefaultRequestHeaders.Authorization;
        var product = new Product { Id = ObjectId.GenerateNewId().ToString(), Type = "PACKAGE", Name = "Group",
            BasePrice = 4000000, Credits = 10, ValidityDays = 90, IsActive = true, FormatRestriction = "GROUP" };
        await fixture.Db.GetCollection<Product>("Products").InsertOneAsync(product);
        var response = await buyer.PostAsJsonAsync("/api/package-purchase/checkout", new { productId = product.Id });
        var link = await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        var qr = link.GetProperty("qr");
        Assert.StartsWith("ST", qr.GetProperty("description").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.PostAsJsonAsync(settings, keep)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(settings, keep with { account = "123456" })).StatusCode);
        (await admin.PostAsJsonAsync(settings, keep with { enabled = false })).EnsureSuccessStatusCode();
        Assert.StartsWith("000201010212", qr.GetProperty("qrCode").GetString());
        var body = JsonSerializer.Serialize(new { id = 789, gateway = "MBBank", accountNumber = "00123",
            transactionDate = DateTime.UtcNow.AddHours(7).ToString("yyyy-MM-dd HH:mm:ss"),
            referenceCode = "FT789", code = qr.GetProperty("description").GetString(), transferType = "in", transferAmount = 4000000 });
        Task<HttpResponseMessage> Send() => bank.PostAsync("/api/payment/sepay/webhook",
            new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send()).StatusCode);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        bank.DefaultRequestHeaders.Add("X-SePay-Timestamp", timestamp);
        bank.DefaultRequestHeaders.Add("X-SePay-Signature", "sha256=" + Convert.ToHexStringLower(
            HMACSHA256.HashData("test-secret"u8, Encoding.UTF8.GetBytes(timestamp + "." + body))));
        for (int i = 0; i < 2; i++)
        {
            var verdict = await (await Send()).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(verdict.GetProperty("success").GetBoolean());
        }
        fixture.BankCode = qr.GetProperty("description").GetString();
        const string path = "/api/payment/reconciliation";
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.GetAsync(path)).StatusCode);
        using var accountant = fixture.Client("Accountant");
        for (int i = 0; i < 2; i++)
        {
            var synced = await accountant.PostAsync(path + "/sync", null);
            var summary = await synced.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<SyncResult>();
            Assert.Equal(1, summary!.Matched);
            Assert.Equal(1, summary.Flagged);
        }
        var list = await accountant.GetFromJsonAsync<ReviewPage>(path + "?search=FT999");
        var row = Assert.Single(list!.Items);
        Assert.Equal("AMOUNT_MISMATCH", row.Reason);
        var decision = new ReviewDecision(row.Id, true, "Verified bank statement");
        (await accountant.PostAsJsonAsync(path + "/decision", decision)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(path + "/decision", decision)).StatusCode);
        Assert.Empty((await admin.GetFromJsonAsync<ReviewPage>(path + "?search=FT999"))!.Items);
        (await admin.PostAsJsonAsync(path + "/decision", decision with { Resolve = false })).EnsureSuccessStatusCode();
        fixture.NextTransfer = true;
        await fixture.Db.GetCollection<PaymentReview>("PaymentReviews").InsertOneAsync(new PaymentReview {
            Id = "sepay:1001", InvoiceId = row.InvoiceId, Provider = "SEPAY", Code = fixture.BankCode,
            BankReference = "FT998", Amount = 1234, Reason = "AMOUNT_MISMATCH"
        });
        (await admin.PostAsync(path + "/sync", null)).EnsureSuccessStatusCode();
        Assert.Equal("sepay:1001", Assert.Single((await admin.GetFromJsonAsync<ReviewPage>(path + "?search=FT998"))!.Items).Id);
        Assert.Equal(1, await fixture.Db.GetCollection<ClientPackage>("ClientPackages").CountDocumentsAsync(x => x.ClientId == customer));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Gateway_package_requires_authenticated_matching_capture_and_grants_once(bool napas)
    {
        var method = napas ? "NAPAS_BANK_TRANSFER" : "CARD";
        await using var app = fixture.WithSePay().WithWebHostBuilder(b => b.UseSetting("PublicSite:BaseUrl", "https://studio.test"));
        using var admin = app.CreateClient();
        using var auth = fixture.Client("Admin");
        admin.DefaultRequestHeaders.Authorization = auth.DefaultRequestHeaders.Authorization;
        var customer = ObjectId.GenerateNewId().ToString();
        using var buyer = app.CreateClient();
        using var identity = fixture.Client("Customer", customer);
        buyer.DefaultRequestHeaders.Authorization = identity.DefaultRequestHeaders.Authorization;
        const string settings = "/api/settings/sepay/card";
        const string ipn = "/api/payment/sepay/card/ipn";
        var input = new { merchant = "TEST", sandbox = true, enabled = !napas, napasEnabled = napas,
            secret = "test-merchant-signing-secret", ipnSecret = "test-ipn-shared-secret" };
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.PostAsJsonAsync(settings, input)).StatusCode);
        var saved = await admin.PostAsJsonAsync(settings, input);
        var view = await saved.EnsureSuccessStatusCode().Content.ReadAsStringAsync();
        Assert.DoesNotContain(input.secret, view);
        Assert.DoesNotContain(input.ipnSecret, view);
        var product = new Product { Id = ObjectId.GenerateNewId().ToString(), Type = "PACKAGE", Name = "Card",
            BasePrice = 4000000, Credits = 10, ValidityDays = 90, IsActive = true, FormatRestriction = "GROUP" };
        await fixture.Db.GetCollection<Product>("Products").InsertOneAsync(product);
        var disabled = await buyer.PostAsJsonAsync("/api/package-purchase/checkout",
            new { productId = product.Id, card = napas, napas = !napas });
        Assert.Equal(HttpStatusCode.Conflict, disabled.StatusCode);
        var response = await buyer.PostAsJsonAsync("/api/package-purchase/checkout", new { productId = product.Id, card = !napas, napas });
        var link = await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        var form = link.GetProperty(napas ? "napas" : "card");
        Assert.Equal("https://pay-sandbox.sepay.vn/v1/checkout/init", form.GetProperty("action").GetString());
        var fields = form.GetProperty("fields");
        var number = fields.GetProperty("order_invoice_number").GetString();
        var url = "https://studio.test/payment-result?orderCode=" + link.GetProperty("orderCode").GetInt64();
        var canonical = $"order_amount=4000000,merchant=TEST,currency=VND,operation=PURCHASE,order_description=Soul Pilates {number![3..]},order_invoice_number={number},payment_method={method},success_url={url},error_url={url}&result=error,cancel_url={url}&result=cancel";
        Assert.Equal(Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(input.secret), Encoding.UTF8.GetBytes(canonical))),
            fields.GetProperty("signature").GetString());
        using var gateway = app.CreateClient();
        var data = new { notification_type = "ORDER_PAID",
            order = new { order_invoice_number = number, order_status = "CAPTURED", order_amount = "4000000.00", order_currency = "VND" },
            transaction = new { transaction_id = "test" + method, payment_method = method, transaction_type = "PAYMENT",
                transaction_status = "APPROVED", transaction_amount = "4000000", transaction_currency = "VND" } };
        Assert.Equal(HttpStatusCode.Unauthorized, (await gateway.PostAsJsonAsync(ipn, data)).StatusCode);
        gateway.DefaultRequestHeaders.Add("X-Secret-Key", "wrong-key");
        Assert.Equal(HttpStatusCode.Unauthorized, (await gateway.PostAsJsonAsync(ipn, data)).StatusCode);
        gateway.DefaultRequestHeaders.Remove("X-Secret-Key");
        gateway.DefaultRequestHeaders.Add("X-Secret-Key", input.ipnSecret);
        var packages = fixture.Db.GetCollection<ClientPackage>("ClientPackages");
        (await gateway.PostAsJsonAsync(ipn, data with { transaction = data.transaction with {
            transaction_id = "wrong" + method, transaction_amount = "10" } })).EnsureSuccessStatusCode();
        (await gateway.PostAsJsonAsync(ipn, data with { transaction = data.transaction with {
            transaction_id = "cross" + method, payment_method = napas ? "CARD" : "NAPAS_BANK_TRANSFER" } })).EnsureSuccessStatusCode();
        Assert.Equal(0, await packages.CountDocumentsAsync(x => x.ClientId == customer));
        var second = data with { transaction = data.transaction with { transaction_id = "other" + method } };
        foreach (var result in await Task.WhenAll(gateway.PostAsJsonAsync(ipn, data), gateway.PostAsJsonAsync(ipn, second)))
            result.EnsureSuccessStatusCode();
        (await gateway.PostAsJsonAsync(ipn, data)).EnsureSuccessStatusCode();
        var reviews = fixture.Db.GetCollection<PaymentReview>("PaymentReviews");
        Assert.Equal(1, await reviews.CountDocumentsAsync(x => x.Code == number && x.Reason == "GATEWAY_METHOD_MISMATCH"));
        Assert.Equal(1, await reviews.CountDocumentsAsync(x => x.Code == number && x.Reason == "LATE_OR_DUPLICATE"));
        (await gateway.PostAsJsonAsync(ipn, data with { notification_type = "TRANSACTION_VOID" })).EnsureSuccessStatusCode();
        Assert.Equal(1, await reviews.CountDocumentsAsync(x => x.Code == number && x.Reason == (napas ? "NAPAS_VOID" : "CARD_VOID")));
        Assert.Equal(1, await packages.CountDocumentsAsync(x => x.ClientId == customer));
    }

    [Theory]
    [InlineData("CARD_FULL")]
    [InlineData("CARD_DEPOSIT")]
    [InlineData("NAPAS_FULL")]
    [InlineData("NAPAS_DEPOSIT")]
    public async Task Gateway_booking_settles_on_one_invoice(string paymentMethod)
    {
        var napas = paymentMethod.StartsWith("NAPAS", StringComparison.Ordinal);
        var method = napas ? "NAPAS_BANK_TRANSFER" : "CARD";
        await using var app = fixture.WithSePay().WithWebHostBuilder(b => b.UseSetting("PublicSite:BaseUrl", "https://studio.test"));
        using var admin = app.CreateClient();
        using var auth = fixture.Client("Admin");
        admin.DefaultRequestHeaders.Authorization = auth.DefaultRequestHeaders.Authorization;
        var customer = ObjectId.GenerateNewId().ToString();
        using var buyer = app.CreateClient();
        using var identity = fixture.Client("Customer", customer);
        buyer.DefaultRequestHeaders.Authorization = identity.DefaultRequestHeaders.Authorization;
        const string settings = "/api/settings/sepay/card";
        const string ipn = "/api/payment/sepay/card/ipn";
        var input = new { merchant = "TEST", sandbox = true, enabled = !napas, napasEnabled = napas,
            secret = "test-merchant-signing-secret", ipnSecret = "test-ipn-shared-secret" };

        (await admin.PostAsJsonAsync(settings, input)).EnsureSuccessStatusCode();
        var session = new CalendarSession { Id = ObjectId.GenerateNewId().ToString(), ClassName = "Test Group",
            IsPublic = true, Format = "GROUP", Capacity = 4, CurrentBookings = 0, DropInPrice = 1000000, StartTime = DateTime.UtcNow.AddDays(2),
            EndTime = DateTime.UtcNow.AddDays(2).AddHours(1) };
        await fixture.Db.GetCollection<CalendarSession>("CalendarSessions").InsertOneAsync(session);
        var reservation = new { sessionId = session.Id, name = "Studio Test", phone = "0901111111", quantity = 1 };
        var hold = await buyer.PostAsJsonAsync("/api/booking/reserve", reservation);
        var attendanceId = (await hold.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("attendanceId").GetString();
        var start = await buyer.PostAsJsonAsync("/api/payment/create-intent", new { attendanceId, paymentMethod });
        var link = (await start.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>()).GetProperty("link");
        using var provider = app.CreateClient();
        provider.DefaultRequestHeaders.Add("X-Secret-Key", input.ipnSecret);
        async Task Pay(JsonElement checkout)
        {
            var fields = checkout.GetProperty(napas ? "napas" : "card").GetProperty("fields");
            var amount = fields.GetProperty("order_amount").GetString();
            var number = fields.GetProperty("order_invoice_number").GetString();
            var body = new { notification_type = "ORDER_PAID",
                order = new { order_invoice_number = number, order_status = "CAPTURED", order_amount = amount, order_currency = "VND" },
                transaction = new { transaction_id = Guid.NewGuid().ToString("N"), payment_method = method, transaction_type = "PAYMENT",
                    transaction_status = "APPROVED", transaction_amount = amount, transaction_currency = "VND" } };
            foreach (var r in await Task.WhenAll(provider.PostAsJsonAsync(ipn, body), provider.PostAsJsonAsync(ipn, body)))
                r.EnsureSuccessStatusCode();
        }
        await Pay(link);
        if (paymentMethod.EndsWith("_DEPOSIT", StringComparison.Ordinal))
        {
            var balance = await buyer.PostAsJsonAsync(Balance, new { attendanceId, method = napas ? "NAPAS" : "CARD",
                expected = 1000000 - link.GetProperty("amount").GetDecimal() });
            await Pay(await balance.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>());
        }
        var invoice = await fixture.Db.GetCollection<Invoice>("Invoices").Find(x => x.ClientId == customer).SingleAsync();
        var payments = await fixture.Db.GetCollection<Payment>("Payments").Find(x => x.InvoiceId == invoice.Id).ToListAsync();
        Assert.Equal(1000000m, payments.Sum(x => x.AmountPaid));
        Assert.Equal(paymentMethod.EndsWith("_FULL", StringComparison.Ordinal) ? 1 : 2, payments.Count);
    }

    private async Task EnableMerchantAsync()
    {
        using var admin = fixture.Client("Admin");
        var credentials = new { enabled = true, clientId = "test-merchant-id", apiKey = "test-api-value",
            checksumKey = "test-signing-value", returnUrl = "https://studio.test/payment-result" };
        (await admin.PostAsJsonAsync(Config, credentials)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Package_requires_verified_payment_even_after_return_and_survives_disabling_new_orders()
    {
        await EnableMerchantAsync();
        using var admin = fixture.Client("Admin");
        using var provider = fixture.Client();
        var customer = ObjectId.GenerateNewId().ToString();
        using var buyer = fixture.Client("Customer", customer);
        var product = new Product { Id = ObjectId.GenerateNewId().ToString(), Type = "PACKAGE", Name = "Group",
            BasePrice = 4000000, Credits = 10, ValidityDays = 90, IsActive = true, FormatRestriction = "GROUP" };
        await fixture.Db.GetCollection<Product>("Products").InsertOneAsync(product);
        var packages = fixture.Db.GetCollection<ClientPackage>("ClientPackages");
        var request = new { productId = product.Id, amount = 1 };
        const string checkout = "/api/package-purchase/checkout";
        var created = await buyer.PostAsJsonAsync(checkout, request);
        var link = await created.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(4000000, link.GetProperty("amount").GetDecimal());
        var id = link.GetProperty("orderCode").GetInt64();
        Assert.Equal($"link{id}", link.GetProperty("linkId").GetString());
        var qr = link.GetProperty("qr");
        Assert.Equal($"TEST{id}", qr.GetProperty("qrCode").GetString());
        Assert.Equal("00123", qr.GetProperty("accountNumber").GetString());
        Assert.Equal($"SP{id}", qr.GetProperty("description").GetString());
        var url = $"/api/payment/payos/status?orderCode={id}&linkId=";
        Assert.Equal(HttpStatusCode.NotFound, (await provider.GetAsync(url + "wrong")).StatusCode);
        var status = await provider.GetFromJsonAsync<JsonElement>(url + $"link{id}&status=PAID&code=00");
        Assert.Equal("PENDING", status.GetProperty("status").GetString());
        var mock = await buyer.PostAsJsonAsync("/api/package-purchase/confirm", new { productId = product.Id, mock = true });
        Assert.Contains(mock.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed, HttpStatusCode.Gone });
        var data = new { code = "00", amount = 4000000, currency = "VND", orderCode = id,
            paymentLinkId = $"link{id}", reference = $"receipt{id}" };
        const string webhook = "/api/payment/payos/webhook";
        var invalid = await provider.PostAsJsonAsync(webhook, OnlinePaymentHttpFixture.Signed(data, "invalid"));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.False(await packages.Find(x => x.ClientId == customer).AnyAsync());
        (await admin.PostAsJsonAsync(Config, new { enabled = false })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await buyer.PostAsJsonAsync(checkout, request)).StatusCode);
        fixture.Transfer(id);
        var receipt = OnlinePaymentHttpFixture.Signed(data,
            $"amount=4000000&code=00&currency=VND&orderCode={id}&paymentLinkId=link{id}&reference=receipt{id}");
        var confirmations = await Task.WhenAll(provider.PostAsJsonAsync(webhook, receipt), provider.PostAsJsonAsync(webhook, receipt));
        Assert.All(confirmations, response => response.EnsureSuccessStatusCode());
        Assert.Equal("PAID", (await provider.GetFromJsonAsync<JsonElement>(url + $"link{id}")).GetProperty("status").GetString());
        var package = await packages.Find(x => x.ClientId == customer).SingleAsync();
        Assert.Equal(10, package.CreditsRemaining);
        var invoice = await fixture.Db.GetCollection<Invoice>("Invoices").Find(x => x.ClientId == customer).SingleAsync();
        Assert.Equal("PAID", invoice.Status);
        Assert.Equal(invoice.Lines.Single().Id, package.InvoiceLineId);
    }

    [Fact]
    public async Task Merchant_settings_require_admin_and_never_return_credentials()
    {
        using var anon = fixture.Client();
        using var staff = fixture.Client("Receptionist");
        using var admin = fixture.Client("Admin");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(Config)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync(Config)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostAsJsonAsync(Config, new { enabled = false })).StatusCode);
        var settings = new { enabled = false, clientId = "test-merchant-id", apiKey = "test-api-value",
            checksumKey = "test-signing-value", returnUrl = "https://studio.test/payment-result" };
        var saved = await admin.PostAsJsonAsync(Config, settings);
        saved.EnsureSuccessStatusCode();
        var json = await admin.GetStringAsync(Config);
        Assert.True(JsonDocument.Parse(json).RootElement.GetProperty("configured").GetBoolean());
        var stored = await fixture.Db.GetCollection<BsonDocument>("PayOsSettings").Find(FilterDefinition<BsonDocument>.Empty).SingleAsync();
        foreach (var secret in new[] { settings.clientId, settings.apiKey, settings.checksumKey })
        {
            Assert.DoesNotContain(secret, json);
            Assert.DoesNotContain(secret, await saved.Content.ReadAsStringAsync());
            Assert.DoesNotContain(secret, stored.ToJson());
        }
    }

    [Fact]
    public async Task Anonymous_requests_cannot_collect_balances_or_buy_packages()
    {
        using var client = fixture.Client();
        var id = ObjectId.GenerateNewId().ToString();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(Balance,
            new { attendanceId = id, method = "QR" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/package-purchase/checkout",
            new { productId = id })).StatusCode);
    }

    [Fact]
    public async Task Customer_cannot_record_cash_or_access_another_booking()
    {
        var ownerId = ObjectId.GenerateNewId().ToString();
        var row = new Attendance { Id = ObjectId.GenerateNewId().ToString(), ClientId = ownerId,
            CalendarSessionId = ObjectId.GenerateNewId().ToString(), Status = "BOOKED",
            PaymentMethod = "PAYOS_DEPOSIT", AmountPaid = 300000, AmountDueAtStudio = 700000 };
        await fixture.Db.GetCollection<Attendance>("Attendances").InsertOneAsync(row);
        using var owner = fixture.Client("Customer", ownerId);
        using var other = fixture.Client("Customer");
        foreach (var method in new[] { "PREPARE_CASH", "CASH" })
        {
            var result = await owner.PostAsJsonAsync(Balance, new { attendanceId = row.Id, method, expected = 700000 });
            Assert.Equal(HttpStatusCode.Forbidden, result.StatusCode);
        }
        var foreign = await other.PostAsJsonAsync(Balance, new { attendanceId = row.Id, method = "QR" });
        Assert.Contains(foreign.StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.NotFound });
        var after = await fixture.Db.GetCollection<Attendance>("Attendances").Find(a => a.Id == row.Id).SingleAsync();
        Assert.Equal(700000m, after.AmountDueAtStudio);
        Assert.Empty(await fixture.Db.GetCollection<Invoice>("Invoices").Find(i => i.ClientId == ownerId).ToListAsync());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Deposit_then_balance_is_collected_once_on_the_original_invoice(bool switchToCash, bool undoCash)
    {
        await EnableMerchantAsync();
        var customer = ObjectId.GenerateNewId().ToString();
        using var web = fixture.Client("Customer", customer);
        using var desk = fixture.Client("Receptionist");
        using var provider = fixture.Client();
        var session = new CalendarSession { Id = ObjectId.GenerateNewId().ToString(), ClassName = "Test Group",
            IsPublic = true, Format = "GROUP", Capacity = 4, CurrentBookings = 0, DropInPrice = 1000000, StartTime = DateTime.UtcNow.AddDays(2),
            EndTime = DateTime.UtcNow.AddDays(2).AddHours(1) };
        await fixture.Db.GetCollection<CalendarSession>("CalendarSessions").InsertOneAsync(session);
        var reservation = new { sessionId = session.Id, name = "Studio Test", phone = "0901111111", quantity = 1 };
        var holds = await Task.WhenAll(web.PostAsJsonAsync("/api/booking/reserve", reservation),
            web.PostAsJsonAsync("/api/booking/reserve", reservation));
        var held = await Task.WhenAll(holds.Select(r => r.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>()));
        var booking = await fixture.Db.GetCollection<Attendance>("Attendances").Find(a => a.ClientId == customer).SingleAsync();
        Assert.All(held, row => Assert.Equal(booking.Id, row.GetProperty("attendanceId").GetString()));
        Assert.Equal(1, (await fixture.Db.GetCollection<CalendarSession>("CalendarSessions")
            .Find(s => s.Id == session.Id).SingleAsync()).CurrentBookings);
        Assert.Equal(HttpStatusCode.Conflict, (await web.PostAsJsonAsync("/api/payment/create-intent",
            new { attendanceId = booking.Id, paymentMethod = "STRIPE_FULL" })).StatusCode);
        var full = await web.PostAsJsonAsync("/api/payment/create-intent",
            new { attendanceId = booking.Id, paymentMethod = "PAYOS_FULL" });
        var fullLink = (await full.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>()).GetProperty("link");
        var cancel = new { attendanceId = booking.Id, orderCode = fullLink.GetProperty("orderCode").GetInt64() };
        using var other = fixture.Client("Customer");
        const string cancelPath = "/api/payment/payos/cancel-booking";
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsJsonAsync(cancelPath, cancel)).StatusCode);
        var closed = await web.PostAsJsonAsync(cancelPath, cancel);
        Assert.Equal("CANCELLED", (await closed.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("status").GetString());
        var start = await web.PostAsJsonAsync("/api/payment/create-intent",
            new { attendanceId = booking.Id, paymentMethod = "PAYOS_DEPOSIT" });
        start.EnsureSuccessStatusCode();
        var link = (await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("link");
        Assert.Equal(300000, link.GetProperty("amount").GetDecimal());
        var id = link.GetProperty("orderCode").GetInt64();
        fixture.Transfer(id);
        var receipt = OnlinePaymentHttpFixture.Signed(new { code = "00", amount = 300000, currency = "VND", orderCode = id,
                paymentLinkId = $"link{id}", reference = $"receipt{id}" },
            $"amount=300000&code=00&currency=VND&orderCode={id}&paymentLinkId=link{id}&reference=receipt{id}");
        for (var i = 0; i < 2; i++)
            (await provider.PostAsJsonAsync("/api/payment/payos/webhook", receipt)).EnsureSuccessStatusCode();
        var invoice = await fixture.Db.GetCollection<Invoice>("Invoices").Find(x => x.ClientId == customer).SingleAsync();
        Assert.Equal("PARTIAL", invoice.Status);
        var deskView = await desk.GetFromJsonAsync<JsonElement>($"/api/invoice/{invoice.Id}");
        Assert.Equal(700000, deskView.GetProperty("balanceDue").GetDecimal());
        Assert.Equal(booking.Id, deskView.GetProperty("lines")[0].GetProperty("attendanceId").GetString());
        Assert.Equal("PAYOS", deskView.GetProperty("payments")[0].GetProperty("paymentMethod").GetString());
        var webView = await web.GetFromJsonAsync<JsonElement>("/api/customer/my-bookings");
        Assert.Equal(700000, webView[0].GetProperty("amountDueAtStudio").GetDecimal());
        Assert.Equal("PAYOS_DEPOSIT", webView[0].GetProperty("paymentMethod").GetString());
        var payment = await fixture.Db.GetCollection<Payment>("Payments").Find(x => x.InvoiceId == invoice.Id).SingleAsync();
        Assert.Equal(300000, payment.AmountPaid);
        Assert.True(deskView.GetProperty("isOnlineDeposit").GetBoolean());
        using var accountant = fixture.Client("Accountant");
        var correctionUrl = $"/api/invoice/{invoice.Id}/payments/{payment.Id}/method";
        foreach (var method in new[] { "CASH", "payOS" })
        {
            var correction = await accountant.PutAsJsonAsync(correctionUrl, new { paymentMethod = method, reason = "Correction" });
            var updatedInvoice = await correction.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(updatedInvoice.GetProperty("isOnlineDeposit").GetBoolean());
            Assert.Equal(method.ToUpperInvariant(), updatedInvoice.GetProperty("paymentMethod").GetString());
            Assert.Equal(700000, updatedInvoice.GetProperty("balanceDue").GetDecimal());
        }
        var request = new { attendanceId = booking.Id, method = "QR" };
        var attempts = await Task.WhenAll(web.PostAsJsonAsync(Balance, request), desk.PostAsJsonAsync(Balance, request));
        var links = await Task.WhenAll(attempts.Select(r => r.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>()));
        Assert.All(links, item => Assert.Equal(700000, item.GetProperty("amount").GetDecimal()));
        Assert.Equal(links[0].GetProperty("orderCode").GetInt64(), links[1].GetProperty("orderCode").GetInt64());

        Assert.Equal(links[0].GetProperty("qr").GetRawText(), links[1].GetProperty("qr").GetRawText());
        var balanceId = links[0].GetProperty("orderCode").GetInt64();
        if (switchToCash)
        {
            var prepare = await desk.PostAsJsonAsync(Balance, new { attendanceId = booking.Id, method = "PREPARE_CASH", expected = 700000 });
            prepare.EnsureSuccessStatusCode();
            Assert.Equal("CASH_READY", (await prepare.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
            var cash = new { attendanceId = booking.Id, method = "CASH", expected = 700000 };
            using var secondDesk = fixture.Client("Receptionist");
            Assert.Equal(HttpStatusCode.Conflict, (await secondDesk.PostAsJsonAsync(Balance, cash)).StatusCode);
            (await desk.PostAsJsonAsync(Balance, cash)).EnsureSuccessStatusCode();
        }
        if (undoCash)
        {
            var settled = await desk.GetFromJsonAsync<JsonElement>($"/api/invoice/{invoice.Id}");
            var cashRow = settled.GetProperty("payments").EnumerateArray().Single(p => p.GetProperty("canUndoCashBalance").GetBoolean());
            var cashId = cashRow.GetProperty("id").GetString();
            var route = $"/api/invoice/{invoice.Id}/payments/{cashId}/undo-cash-balance";
            using var admin = fixture.Client("Admin");
            for (var i = 0; i < 2; i++)
                Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync(route, new { reason = "wrong button" })).StatusCode);
            var reopened = await desk.GetFromJsonAsync<JsonElement>($"/api/invoice/{invoice.Id}");
            Assert.Equal(700000, reopened.GetProperty("balanceDue").GetDecimal());
            var next = await desk.PostAsJsonAsync(Balance, request);
            var replacement = await next.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(700000, replacement.GetProperty("amount").GetDecimal());
            var newId = replacement.GetProperty("orderCode").GetInt64();
            Assert.NotEqual(balanceId, newId);
            balanceId = newId;
        }
        var balanceReceipt = OnlinePaymentHttpFixture.Signed(new { code = "00", amount = 700000, currency = "VND", orderCode = balanceId,
                paymentLinkId = $"link{balanceId}", reference = $"receipt{balanceId}" },
            $"amount=700000&code=00&currency=VND&orderCode={balanceId}&paymentLinkId=link{balanceId}&reference=receipt{balanceId}");
        // Includes the case of a late bank transfer following a cash collection.
        fixture.Transfer(balanceId);
        for (var i = 0; i < 2; i++)
            (await provider.PostAsJsonAsync("/api/payment/payos/webhook", balanceReceipt)).EnsureSuccessStatusCode();
        var final = await fixture.Db.GetCollection<Invoice>("Invoices").Find(x => x.ClientId == customer).SingleAsync();
        Assert.Equal(invoice.Id, final.Id);
        Assert.Equal("PAID", final.Status);
        var payments = await fixture.Db.GetCollection<Payment>("Payments").Find(x => x.InvoiceId == invoice.Id).ToListAsync();
        Assert.Equal(undoCash ? 4 : 2, payments.Count);
        Assert.Equal(1000000m, payments.Sum(x => x.AmountPaid));
        var cashFinal = switchToCash && !undoCash;
        Assert.Equal(cashFinal ? 700000m : 0m, payments.Where(x => x.PaymentMethod == "CASH").Sum(x => x.AmountPaid));
        Assert.Equal(cashFinal ? 300000m : 1000000m, payments.Where(x => x.PaymentMethod == "PAYOS").Sum(x => x.AmountPaid));
        var reviews = await fixture.Db.GetCollection<PaymentReview>("PaymentReviews").Find(x => x.InvoiceId == invoice.Id).ToListAsync();
        Assert.Equal(cashFinal ? 1 : 0, reviews.Count);
        var updated = await fixture.Db.GetCollection<Attendance>("Attendances").Find(a => a.Id == booking.Id).SingleAsync();
        Assert.Equal("BOOKED", updated.Status);
        Assert.Equal(0m, updated.AmountDueAtStudio);
        deskView = await desk.GetFromJsonAsync<JsonElement>($"/api/invoice/{invoice.Id}");
        webView = await web.GetFromJsonAsync<JsonElement>("/api/customer/my-bookings");
        Assert.Equal(0, deskView.GetProperty("balanceDue").GetDecimal());
        Assert.Equal(0, webView[0].GetProperty("amountDueAtStudio").GetDecimal());
        Assert.Equal(1000000, webView[0].GetProperty("amountPaid").GetDecimal());
        if (cashFinal)
        {
            var cashId = payments.Single(p => p.PaymentMethod == "CASH").Id;
            var undo = $"/api/invoice/{invoice.Id}/payments/{cashId}/undo-cash-balance";
            var requestUndo = new { reason = "Wrong button" };
            Assert.Equal(HttpStatusCode.Forbidden, (await desk.PostAsJsonAsync(undo, requestUndo)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await accountant.PostAsJsonAsync(undo, new { reason = " " })).StatusCode);
            // A late bank transfer is already in review. Do not reopen collection.
            Assert.Equal(HttpStatusCode.Conflict, (await accountant.PostAsJsonAsync(undo, requestUndo)).StatusCode);
        }
    }
}
