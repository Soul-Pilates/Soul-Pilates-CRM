using SoulPilates.SharedKernel;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;
using Microsoft.Extensions.Configuration;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

// https://payos.vn/docs/api/ (payment-requests v2, not payouts)
public sealed class PayOsGateway(HttpClient http, MongoDbContext db, IConfiguration config) : IPayOsGateway
{
    private sealed class Credentials
    {
        public string Id { get; set; } = "merchant";
        public bool Enabled { get; set; }
        public string? ReturnUrl { get; set; }
        public string ClientId { get; set; } = "";
        public string ApiKey { get; set; } = "";
        public string ChecksumKey { get; set; } = "";
        public bool Complete => ClientId != "" && ApiKey != "" && ChecksumKey != "" && ReturnUrl != null;
    }
    private readonly IMongoCollection<Credentials> _keys = db.GetCollection<Credentials>("PayOsSettings");
    private string Master => config["JwtSettings:Secret"] ?? throw new InvalidOperationException();
    private Task<Credentials> ReadAsync() => _keys.Find(x => x.Id == "merchant").FirstOrDefaultAsync();
    public async Task<PayOsStatus> StatusAsync()
    {
        var c = await ReadAsync() ?? new();
        return new(c.Enabled && c.Complete, c.Complete, c.ReturnUrl);
    }

    public async Task<PayOsStatus> ConfigureAsync(PayOsOptions options)
    {
        await using var gate = await PaymentLock.TakeAsync(db, "merchant");
        var c = await ReadAsync() ?? new();
        if (!string.IsNullOrWhiteSpace(options.ReturnUrl))
        {
            if (!Uri.TryCreate(options.ReturnUrl.Trim(), UriKind.Absolute, out var u)
                || u.Scheme != "https" || u.UserInfo != "" || u.Fragment != "" || u.Query != "")
                throw new ArgumentException("HTTPS return URL required.");
            c.ReturnUrl = u.AbsoluteUri;
        }
        string Update(string? value, string old)
        {
            if (string.IsNullOrWhiteSpace(value)) return old;
            if (value.Length > 512 || value.Trim().Any(char.IsControl)) throw new ArgumentException("Invalid key.");
            return SettingsEncryptionHelper.Encrypt(value.Trim(), Master);
        }
        c.ClientId = Update(options.ClientId, c.ClientId);
        c.ApiKey = Update(options.ApiKey, c.ApiKey);
        c.ChecksumKey = Update(options.ChecksumKey, c.ChecksumKey);
        if (options.Enabled && !c.Complete) throw new ArgumentException("Incomplete configuration.");
        c.Enabled = options.Enabled;
        await _keys.ReplaceOneAsync(x => x.Id == c.Id, c, new ReplaceOptions { IsUpsert = true });
        return await StatusAsync();
    }

    public static string Sign(string key, string data) => Convert.ToHexStringLower(
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(data)));

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static object? Ordered(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().OrderBy(x => x.Name, StringComparer.Ordinal)
            .ToDictionary(x => x.Name, x => Ordered(x.Value)),
        JsonValueKind.Array => e.EnumerateArray().Select(Ordered).ToArray(),
        _ => e
    };
    private static string Value(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null => "",
        JsonValueKind.String => e.GetString() is null or "null" or "undefined" ? "" : e.GetString()!,
        JsonValueKind.Object or JsonValueKind.Array => JsonSerializer.Serialize(Ordered(e), Compact),
        _ => e.GetRawText()
    };
    public static bool ValidSignature(JsonElement envelope, string key)
    {
        if (key.Length == 0 || envelope.ValueKind != JsonValueKind.Object ||
            !envelope.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
            !envelope.TryGetProperty("signature", out var sig) || sig.ValueKind != JsonValueKind.String ||
            sig.GetString() is not { Length: 64 } signature || !signature.All(Uri.IsHexDigit)) return false;
        var fields = data.EnumerateObject().OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
        if (fields.DistinctBy(x => x.Name).Count() != fields.Count) return false;
        var canonical = string.Join("&", fields.Select(x => $"{x.Name}={Value(x.Value)}"));
        return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(Sign(key, canonical)), Convert.FromHexString(signature));
    }
    public async Task<PayOsReceipt?> VerifyAsync(JsonElement payload)
    {
        var c = await ReadAsync();
        if (c == null || !ValidSignature(payload, SettingsEncryptionHelper.Decrypt(c.ChecksumKey, Master))) return null;
        var d = payload.GetProperty("data");
        if (Text(payload, "code") != "00" || !payload.TryGetProperty("success", out var success) ||
            success.ValueKind != JsonValueKind.True || Text(d, "code") != "00" || Text(d, "currency") != "VND" ||
            !d.TryGetProperty("orderCode", out var order) || order.ValueKind != JsonValueKind.Number || !order.TryGetInt64(out var id) ||
            !d.TryGetProperty("amount", out var amount) || amount.ValueKind != JsonValueKind.Number || !amount.TryGetInt64(out var paid) ||
            Text(d, "paymentLinkId") is not { Length: > 0 } link || Text(d, "reference") is not { Length: > 0 } reference) return null;
        return new(id, link, paid, reference);
    }

    public Task<PayOsResult> CreateAsync(PayOsAttempt attempt) => SendAsync(attempt.OrderCode, attempt, false);
    public Task<PayOsResult> LookupAsync(long orderCode, bool cancel = false) => SendAsync(orderCode, null, cancel);

    private static string? Text(JsonElement d, string key) =>
        d.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private async Task<PayOsResult> SendAsync(long id, PayOsAttempt? create, bool cancel)
    {
        var c = await ReadAsync();
        if (c == null || !c.Complete || (create != null && !c.Enabled)) throw new InvalidOperationException("PAYOS.DISABLED");
        var key = SettingsEncryptionHelper.Decrypt(c.ChecksumKey, Master);
        var path = "https://api-merchant.payos.vn/v2/payment-requests" +
            (create != null ? "" : $"/{id}" + (cancel ? "/cancel" : ""));
        using var request = new HttpRequestMessage(create != null || cancel ? HttpMethod.Post : HttpMethod.Get, path);
        request.Headers.Add("x-client-id", SettingsEncryptionHelper.Decrypt(c.ClientId, Master));
        request.Headers.Add("x-api-key", SettingsEncryptionHelper.Decrypt(c.ApiKey, Master));
        if (create != null)
        {
            var amount = checked((long)create.Amount);
            var description = $"SP{id % 10000000:D7}";
            var returnUrl = c.ReturnUrl;
            var signature = Sign(key, FormattableString.Invariant(
                $"amount={amount}&cancelUrl={returnUrl}&description={description}&orderCode={id}&returnUrl={returnUrl}"));
            request.Content = JsonContent.Create(new { amount, cancelUrl = returnUrl, description, orderCode = id,
                returnUrl, expiredAt = new DateTimeOffset(create.ExpiresAt).ToUnixTimeSeconds(), signature });
        }
        if (cancel) request.Content = JsonContent.Create(new { cancellationReason = "Studio collection or expiry" });
        using var response = await http.SendAsync(request);
        if (create != null && response.StatusCode is System.Net.HttpStatusCode.BadRequest
            or System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
            or System.Net.HttpStatusCode.UnprocessableEntity or System.Net.HttpStatusCode.TooManyRequests)
            throw new PayOsRejectedException();
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        if (Text(body, "code") != "00" || !ValidSignature(body, key)) throw new InvalidOperationException("PAYOS.UNVERIFIED");
        var d = body.GetProperty("data");
        var link = Text(d, create == null ? "id" : "paymentLinkId");
        var status = Text(d, "status");
        var total = d.GetProperty("amount").GetInt64();
        if (d.GetProperty("orderCode").GetInt64() != id || string.IsNullOrWhiteSpace(link) || string.IsNullOrWhiteSpace(status))
            throw new InvalidOperationException("PAYOS.MISMATCH");
        if (create != null)
        {
            if (total != create.Amount || status != "PENDING" || Text(d, "currency") != "VND" ||
                !Uri.TryCreate(Text(d, "checkoutUrl"), UriKind.Absolute, out var url) ||
                url.Scheme != "https" || url.Host != "pay.payos.vn") throw new InvalidOperationException("PAYOS.MISMATCH");
            var payload = Text(d, "qrCode");
            var qr = string.IsNullOrWhiteSpace(payload) ? null : new PayOsQr(payload, Text(d, "bin"),
                Text(d, "accountNumber"), Text(d, "accountName"), Text(d, "description"));
            return new(id, link, total, status, 0, CheckoutUrl: url.AbsoluteUri, Qr: qr);
        }
        var received = d.GetProperty("amountPaid").GetInt64();
        string? reference = null;
        if (d.TryGetProperty("transactions", out var tx) && tx.ValueKind == JsonValueKind.Array && tx.GetArrayLength() == 1
            && tx[0].GetProperty("amount").GetInt64() == received)
            reference = Text(tx[0], "reference");
        if (d.GetProperty("amountRemaining").GetInt64() != total - received ||
            (received != 0 && string.IsNullOrWhiteSpace(reference)) ||
            (received == 0 && tx.ValueKind == JsonValueKind.Array && tx.GetArrayLength() > 0))
            status = "REVIEW";
        return new(id, link, total, status, received, reference);
    }
}

internal sealed class PayOsRejectedException : InvalidOperationException;
