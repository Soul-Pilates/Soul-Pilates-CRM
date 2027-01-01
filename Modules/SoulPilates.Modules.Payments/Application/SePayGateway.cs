using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using MongoDB.Driver;
using SoulPilates.Modules.Payments.Contracts;
using SoulPilates.SharedKernel;

namespace SoulPilates.Modules.Payments.Application;

internal sealed class SePayGateway(IMongoDatabase db, IConfiguration config) : ISePayGateway
{
    private sealed class Merchant
    {
        public string Id { get; set; } = "card";
        public bool Enabled { get; set; }
        public bool NapasEnabled { get; set; }
        public bool Sandbox { get; set; } = true;
        public string Code { get; set; } = "";
        public string SigningKey { get; set; } = "";
        public string IpnKey { get; set; } = "";
    }

    private readonly IMongoCollection<Merchant> rows = db.GetCollection<Merchant>("SePayCardSettings");
    private string Master => config["JwtSettings:Secret"] ?? throw new InvalidOperationException();
    private async Task<Merchant?> ReadAsync() => await rows.Find(x => x.Id == "card").FirstOrDefaultAsync();
    public async Task<(bool Card, bool Napas)> ChannelsAsync()
    {
        var m = await ReadAsync();
        return (m?.Enabled == true, m?.NapasEnabled == true);
    }

    public async Task<object> StatusAsync()
    {
        var m = await ReadAsync() ?? new();
        return new { m.Enabled, m.NapasEnabled, m.Sandbox, merchant = m.Code, configured = m.SigningKey.Length > 0 };
    }

    public async Task<bool> ConfigureAsync(GatewaySettings input)
    {
        await using var gate = await PaymentLock.TakeAsync(db, SePaySettings.Lock);
        var m = await ReadAsync() ?? new();
        var code = input.Merchant?.Trim() ?? "";
        if (!Regex.IsMatch(code, @"\A[A-Za-z0-9_-]{1,100}\z")) return false;
        var rotate = m.Code != code || m.Sandbox != input.Sandbox ||
            !string.IsNullOrEmpty(input.Secret) || !string.IsNullOrEmpty(input.IpnSecret);
        if (rotate)
        {
            if (input.Secret is not { Length: >= 16 and <= 512 } || input.IpnSecret is not { Length: >= 16 and <= 512 } ||
                input.Secret == input.IpnSecret || input.Secret.Any(char.IsWhiteSpace) || input.IpnSecret.Any(char.IsWhiteSpace) ||
                input.Secret.StartsWith(input.Sandbox ? "spsk_live_" : "spsk_test_", StringComparison.Ordinal)) return false;
            if (await db.GetCollection<PayOsAttempt>("PayOsAttempts").Find(x => x.GatewayMethod != null &&
                (x.Status == "PENDING" || x.Status == "APPLYING")).AnyAsync()) return false;
            m.SigningKey = SettingsEncryptionHelper.Encrypt(input.Secret, Master);
            m.IpnKey = SettingsEncryptionHelper.Encrypt(input.IpnSecret, Master);
        }
        m.Code = code;
        m.Sandbox = input.Sandbox;
        m.Enabled = input.Enabled;
        m.NapasEnabled = input.NapasEnabled;
        await rows.ReplaceOneAsync(x => x.Id == "card", m, new ReplaceOptions { IsUpsert = true });
        return true;
    }

    public async Task<bool> AuthenticateAsync(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        var m = await ReadAsync();
        return m != null && m.IpnKey.Length > 0 && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(SettingsEncryptionHelper.Decrypt(m.IpnKey, Master)));
    }

    public async Task<GatewayForm> CheckoutAsync(PayOsAttempt attempt)
    {
        var m = await ReadAsync();
        var enabled = attempt.GatewayMethod switch
        {
            CheckoutChannel.Card => m?.Enabled == true,
            CheckoutChannel.Napas => m?.NapasEnabled == true,
            _ => false
        };
        if (m == null || !enabled || !Uri.TryCreate(config["PublicSite:BaseUrl"], UriKind.Absolute, out var site)
            || site.Scheme != "https") throw new InvalidOperationException("GATEWAY.DISABLED");
        var redirect = site.GetLeftPart(UriPartial.Authority) + "/payment-result?orderCode=" + attempt.OrderCode;
        // SePay signs this exact sequence. Never sort fields or include the signature itself.
        var fields = new Dictionary<string, string>
        {
            ["order_amount"] = attempt.Amount.ToString("0", CultureInfo.InvariantCulture),
            ["merchant"] = m.Code, ["currency"] = "VND", ["operation"] = "PURCHASE",
            ["order_description"] = "Soul Pilates " + attempt.OrderCode,
            ["order_invoice_number"] = (attempt.GatewayMethod == CheckoutChannel.Napas ? "SPN" : "SPC") + attempt.OrderCode,
            ["payment_method"] = attempt.GatewayMethod!,
            ["success_url"] = redirect, ["error_url"] = redirect + "&result=error",
            ["cancel_url"] = redirect + "&result=cancel"
        };
        var message = string.Join(",", fields.Select(x => x.Key + "=" + x.Value));
        var secret = SettingsEncryptionHelper.Decrypt(m.SigningKey, Master);
        fields["signature"] = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(message)));
        return new(m.Sandbox ? "https://pay-sandbox.sepay.vn/v1/checkout/init" : "https://pay.sepay.vn/v1/checkout/init", fields);
    }
}
