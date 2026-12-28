using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using SoulPilates.Core.Entities;
using SoulPilates.Services;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

public sealed class PayOsSignatureTests
{
    [Fact]
    public void Canonicalization_preserves_unicode_and_array_order_and_normalizes_nulls()
    {
        // Independent Python hmac.digest fixture, including non-ASCII UTF-8.
        var data = JsonSerializer.SerializeToElement(new {
            signature = "8fcd1f37b9908b6bff22d4268deb7dfcbca4a7dd9e2f3c314d2d30eb5af6a717",
            data = new { note = (string?)null, description = "Đặt cọc", currency = "VND",
                transactions = new[] { new { reference = "ABC", amount = 500000 } }, amount = 500000 }
        });
        Assert.True(PayOsGateway.ValidSignature(data, "unit-test-key"));
        Assert.False(PayOsGateway.ValidSignature(data, "wrong"));
        using var forged = JsonDocument.Parse(data.GetRawText().Replace("500000", "400000"));
        Assert.False(PayOsGateway.ValidSignature(forged.RootElement, "unit-test-key"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"data\":{},\"signature\":null}")]
    [InlineData("{\"data\":{},\"signature\":\"XYZ\"}")]
    [InlineData("[]")]
    public void Malformed_payloads_fail_closed(string json)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.False(PayOsGateway.ValidSignature(doc.RootElement, "test"));
    }
}

public class PayOsGatewayTests(MongoFixture mongo) : IClassFixture<MongoFixture>
{
    private sealed class Handler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("https://api-merchant.payos.vn/v2/payment-requests", request.RequestUri?.AbsoluteUri);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("test-client", request.Headers.GetValues("x-client-id").Single());
            Assert.Equal("test-api", request.Headers.GetValues("x-api-key").Single());
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal(1800000000, body.GetProperty("expiredAt").GetInt64());
            Assert.Equal("170bac61a10417172859f28041119fc73648e886f50548affafa739349065ad1", body.GetProperty("signature").GetString());
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { code = "00", data = new { amount = 150000 }, signature = "invalid" }) };
        }
    }

    [Fact]
    public async Task Signed_requests_must_receive_signed_responses_and_disabled_links_still_verify()
    {
        using var http = new HttpClient(new Handler());
        var g = new PayOsGateway(http, mongo.Context.Database, new ConfigurationManager { ["JwtSettings:Secret"] = "test-only-master" });
        await g.ConfigureAsync(new(true, "test-client", "test-api", "unit-test-key", "https://studio.test/result"));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => g.CreateAsync(new PayOsAttempt
            { Amount = 150000, OrderCode = 1234, ExpiresAt = DateTimeOffset.FromUnixTimeSeconds(1800000000).UtcDateTime }));
        Assert.Equal("PAYOS.UNVERIFIED", ex.Message);
        await g.ConfigureAsync(new(false, null, null, null, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => g.CreateAsync(new()));
        var signature = PayOsGateway.Sign("unit-test-key", "amount=150000&code=00&currency=VND&orderCode=1234&paymentLinkId=link&reference=TX");
        var data = new { amount = 150000, code = "00", currency = "VND", orderCode = 1234, paymentLinkId = "link", reference = "TX" };
        Assert.NotNull(await g.VerifyAsync(JsonSerializer.SerializeToElement(new { signature, data, code = "00", success = true })));
        Assert.Null(await g.VerifyAsync(JsonSerializer.SerializeToElement(new { signature, data, code = "00", success = false })));
        Assert.Null(await g.VerifyAsync(JsonSerializer.SerializeToElement(new { signature, data, code = "01", success = true })));
    }
}
