using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using MongoDB.Driver;
using SoulPilates.SharedKernel;
using SoulPilates.Modules.Payments.Contracts;

namespace SoulPilates.Modules.Payments.Application;

internal sealed class SePaySettings(IMongoDatabase db, IConfiguration config) : ISePaySource, ISePaySettings
{
    public const string Lock = "sepay:settings";
    private sealed class Merchant
    {
        public string Id { get; set; } = "merchant";
        public bool Enabled { get; set; }
        public string Bin { get; set; } = "";
        public string Gateway { get; set; } = "";
        public string Account { get; set; } = "";
        public string Name { get; set; } = "";
        public string Prefix { get; set; } = "SP";
        public string ApiToken { get; set; } = "";
        public string BankAccountId { get; set; } = "";
        public bool Sandbox { get; set; } = true;
        public bool AutoReconcile { get; set; }
        public string Secret { get; set; } = "";
    }

    private readonly IMongoCollection<Merchant> _rows = db.GetCollection<Merchant>("SePaySettings");
    private string Master => config["JwtSettings:Secret"] ?? throw new InvalidOperationException();
    private async Task<Merchant> ReadAsync() => await _rows.Find(x => x.Id == "merchant").FirstOrDefaultAsync() ?? new();
    private static object Public(Merchant m) => new { m.Enabled, m.Bin, m.Gateway, m.Account, m.Name, m.Prefix,
        hasSecret = m.Secret.Length > 0, hasApiToken = m.ApiToken.Length > 0, m.BankAccountId, m.Sandbox, m.AutoReconcile };
    public async Task<object> StatusAsync() => Public(await ReadAsync());
    public async Task<SePay> LoadAsync()
    {
        var m = await ReadAsync();
        return new(m.Bin, m.Account, m.Name, m.Gateway, SettingsEncryptionHelper.Decrypt(m.Secret, Master), m.Prefix, m.Enabled);
    }

    internal sealed record Connection(string Token, string AccountId, string Account, string Bin, bool Sandbox);
    internal async Task<Connection?> ConnectionAsync(bool scheduled)
    {
        var m = await ReadAsync();
        if ((scheduled && !m.AutoReconcile) || m.ApiToken == "" || m.BankAccountId == "") return null;
        return new(SettingsEncryptionHelper.Decrypt(m.ApiToken, Master), m.BankAccountId, m.Account, m.Bin, m.Sandbox);
    }

    private static Merchant Validate(SePayInput input)
    {
        var m = new Merchant { Enabled = input.Enabled, Bin = input.Bin?.Trim() ?? "",
            Account = input.Account?.Trim() ?? "", Gateway = input.Gateway?.Trim() ?? "",
            Name = input.Name?.Trim() ?? "", Prefix = input.Prefix?.Trim().ToUpperInvariant() ?? "SP" };
        if (!Regex.IsMatch(m.Bin, @"\A[0-9]{6}\z") || !Regex.IsMatch(m.Account, @"\A[A-Za-z0-9]{1,19}\z")
            || !Regex.IsMatch(m.Prefix, @"\A[A-Z]{2,5}\z") || m.Gateway.Length is 0 or > 60 ||
            m.Name.Length > 100 || (m.Gateway + m.Name).Any(char.IsControl)) throw new ArgumentException();
        return m;
    }

    public static PayOsQr Preview(SePayInput input)
    {
        var m = Validate(input);
        return new SePay(m.Bin, m.Account, m.Name, m.Gateway, "preview", m.Prefix)
            .CreateQr(new PayOsAttempt { Amount = 10000, OrderCode = 0 });
    }

    public async Task<object> SaveAsync(SePayInput input)
    {
        var m = Validate(input);
        await using var gate = await PaymentLock.TakeAsync(db, Lock);
        var old = await ReadAsync();
        var rotate = !string.IsNullOrWhiteSpace(input.Secret);
        if ((rotate || old.Account != m.Account || old.Bin != m.Bin || old.Gateway != m.Gateway || old.Prefix != m.Prefix)
            && await db.GetCollection<PayOsAttempt>("PayOsAttempts").Find(o => o.Provider == "SEPAY" && o.GatewayMethod == null &&
                (o.Status == "APPLYING" || o.Status == "CREATING" || (o.Status == "PENDING" && o.ExpiresAt > DateTime.UtcNow))).AnyAsync())
            throw new InvalidOperationException("SEPAY.PENDING");
        if (input.Secret is { } key && (key.Length > 512 || key.Any(char.IsControl))) throw new ArgumentException();
        m.Secret = rotate ? SettingsEncryptionHelper.Encrypt(input.Secret!.Trim(), Master) : old.Secret;
        if (m.Enabled && m.Secret.Length == 0) throw new ArgumentException();
        m.Sandbox = input.Sandbox ?? old.Sandbox;
        m.AutoReconcile = input.AutoReconcile ?? old.AutoReconcile;
        m.BankAccountId = input.BankAccountId?.Trim() ?? old.BankAccountId;
        if (m.BankAccountId != "" && !Guid.TryParseExact(m.BankAccountId, "D", out _)) throw new ArgumentException();
        var token = input.ApiToken?.Trim();
        if (token is { Length: > 1024 } || token?.Any(c => c < 33 || c > 126) == true) throw new ArgumentException();
        m.ApiToken = !string.IsNullOrEmpty(token) ? SettingsEncryptionHelper.Encrypt(token, Master)
            : m.Sandbox == old.Sandbox && m.Account == old.Account && m.Bin == old.Bin ? old.ApiToken : "";
        if (m.AutoReconcile && (m.BankAccountId == "" || m.ApiToken == "")) throw new ArgumentException();
        await _rows.ReplaceOneAsync(x => x.Id == m.Id, m, new ReplaceOptions { IsUpsert = true });
        return Public(m);
    }
}
