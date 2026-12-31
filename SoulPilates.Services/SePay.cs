using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Entities;

namespace SoulPilates.Services;

public sealed class SePay(string? bin, string? account, string? name, string? gateway, string? secret,
    string prefix = "SP", bool acceptNew = true) : ISePaySource
{
    public Task<SePay> LoadAsync() => Task.FromResult(this);
    public bool Enabled => acceptNew && Configured;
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

public partial class PaymentService
{
    public async Task<bool> ReceiveSePayAsync(SePay.Transfer transfer)
    {
        if (_sePay == null || transfer.Id <= 0) return false;
        var merchant = await _sePay.LoadAsync();
        var id = transfer.Id.ToString(CultureInfo.InvariantCulture);
        await using var delivery = await PaymentLock.TakeAsync(_db, "sepay:" + id);
        var events = _db.GetCollection<BsonDocument>("SePayEvents");
        var filter = Builders<BsonDocument>.Filter.Eq("_id", id);
        var code = transfer.Code?.ToUpperInvariant() ?? "";
        var number = Regex.IsMatch(code, @"\A[A-Z]{2,6}[1-9][0-9]{12}\z") ? long.Parse(code[^13..]) : 0;
        var amount = transfer.TransferAmount;
        var row = await events.FindOneAndUpdateAsync(filter, Builders<BsonDocument>.Update
            .SetOnInsert("ReferenceCode", transfer.ReferenceCode ?? "").SetOnInsert("OrderCode", number).SetOnInsert("Amount", amount).SetOnInsert("ReceivedAt", DateTime.UtcNow),
            new FindOneAndUpdateOptions<BsonDocument> { IsUpsert = true, ReturnDocument = ReturnDocument.After });
        if (row["OrderCode"].AsInt64 != number || row["Amount"].ToDecimal() != amount) return false;
        if (row.TryGetValue("Success", out var verdict)) return verdict.AsBoolean;
        var found = await Orders.Find(o => o.OrderCode == number && o.Provider == "SEPAY").FirstOrDefaultAsync();
        var paid = false;
        string? reason = "UNMATCHED";
        if (found != null && found.Qr?.Description == code)
        {
            await using var gate = await PaymentLock.TakeAsync(_db, found.Scope);
            var order = await Orders.Find(o => o.OrderCode == number).FirstAsync();
            if (transfer.TransferType != "in" || !merchant.Matches(transfer, order.Qr)) reason = "WRONG_RECIPIENT_OR_DIRECTION";
            else if (amount != order.Amount) reason = "AMOUNT_MISMATCH";
            else if (order.Status == "PAID" && order.Reference == id) paid = true;
            else if (order.Status != "PENDING" || order.ExpiresAt <= DateTime.UtcNow) reason = "LATE_OR_DUPLICATE";
            else if (!merchant.IsWithinPaymentWindow(transfer.TransactionDate, order)) reason = "INVALID_TRANSACTION_TIME";
            else
            {
                await ApplyAsync(order, "SEPAY", id);
                paid = order.Status == "PAID";
                reason = null; // ApplyAsync records any settlement failure.
            }
        }
        if (!paid && reason != null)
            await ReviewAsync(new() { Id = "sepay:" + id, Provider = "SEPAY", Reference = id,
                Reason = reason, Amount = amount, Expected = found?.Amount ?? 0,
                InvoiceId = found?.InvoiceId, AttendanceId = found?.AttendanceId });
        await events.UpdateOneAsync(filter, Builders<BsonDocument>.Update.Set("Success", paid));
        return paid;
    }
}
