using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SoulPilates.Modules.Payments.Contracts;

public interface ISePaySource
{
    Task<SePay> LoadAsync();
}

public sealed record SePayInput(bool Enabled, string? Bin, string? Gateway, string? Account,
    string? Name, string? Prefix, string? Secret, string? ApiToken = null,
    string? BankAccountId = null, bool? Sandbox = null, bool? AutoReconcile = null);

public interface ISePaySettings
{
    Task<object> StatusAsync();
    Task<object> SaveAsync(SePayInput input);
}

public interface ISePayWebhook
{
    Task<bool> ReceiveSePayAsync(SePay.Transfer transfer);
}

public sealed class SePay(string? bin, string? account, string? name, string? gateway, string? secret,
    string prefix = "SP", bool acceptNew = true) : ISePaySource
{
    public Task<SePay> LoadAsync() => Task.FromResult(this);
    public bool Enabled => acceptNew && Configured && Regex.IsMatch(prefix, @"\A[A-Z]{2,5}\z");
    private bool Configured => Regex.IsMatch(bin ?? "", @"\A[0-9]{6}\z") &&
        Regex.IsMatch(account ?? "", @"\A[A-Za-z0-9]{1,19}\z") &&
        !string.IsNullOrWhiteSpace(gateway) && !string.IsNullOrWhiteSpace(secret);

    public bool IsWithinPaymentWindow(string? transactionDate, PayOsAttempt order)
    {
        if (!DateTime.TryParseExact(transactionDate, "yyyy-MM-dd HH:mm:ss",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var localTime)) return false;

        var start = order.CreatedAt.AddHours(7);
        if (localTime >= order.ExpiresAt.AddHours(7)) return false;
        // SePay can report only the minute. Tolerate its start, never extend expiry.
        var creationMinute = start.AddTicks(-(start.Ticks % TimeSpan.TicksPerMinute));
        return localTime >= start.AddSeconds(-1) || localTime == creationMinute;
    }

    public bool Authenticate(string timestamp, string signature, byte[] body)
    {
        if (!Configured || !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - seconds) > 300) return false;
        using var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret!));
        mac.AppendData(Encoding.ASCII.GetBytes(timestamp + "."));
        mac.AppendData(body);
        var expected = "sha256=" + Convert.ToHexStringLower(mac.GetHashAndReset());
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(signature));
    }

    public bool Matches(Transfer transfer, PayOsQr? qr) => Configured && qr?.Bin == bin &&
        qr?.AccountNumber == account && transfer.AccountNumber == account &&
        string.Equals(transfer.Gateway, gateway, StringComparison.OrdinalIgnoreCase);

    public sealed record Transfer(long Id, string? Gateway, string? AccountNumber, string? Code,
        string? TransferType, decimal TransferAmount, string? TransactionDate, string? ReferenceCode = null);

    // VietQR NAPAS transfer to account. Encode only ASCII fields, render locally.
    public PayOsQr CreateQr(PayOsAttempt order)
    {
        if (!Enabled) throw new InvalidOperationException("SEPAY.DISABLED");
        static string Field(string tag, string value) => tag + value.Length.ToString("D2") + value;
        var code = prefix + order.OrderCode;
        var merchant = Field("00", "A000000727") + Field("01", Field("00", bin!) + Field("01", account!)) + Field("02", "QRIBFTTA");
        var payload = "000201010212" + Field("38", merchant) + "5303704" +
            Field("54", order.Amount.ToString("0", CultureInfo.InvariantCulture)) + "5802VN" +
            Field("62", Field("08", code)) + "6304";
        int crc = 0xffff;
        foreach (byte b in Encoding.ASCII.GetBytes(payload))
        {
            crc ^= b << 8;
            for (int i = 0; i < 8; i++)
                crc = ((crc << 1) ^ ((crc & 0x8000) == 0 ? 0 : 0x1021)) & 0xffff;
        }
        return new(payload + crc.ToString("X4"), bin, account, name, code);
    }
}
