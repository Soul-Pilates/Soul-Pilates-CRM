using System.Globalization;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Modules.Payments.Contracts;

namespace SoulPilates.Modules.Payments.Application;

internal sealed partial class PaymentService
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
                Code = code, BankReference = transfer.ReferenceCode, Reason = reason, Amount = amount, Expected = found?.Amount ?? 0,
                InvoiceId = found?.InvoiceId, AttendanceId = found?.AttendanceId });
        await events.UpdateOneAsync(filter, Builders<BsonDocument>.Update.Set("Success", paid));
        return paid;
    }
}
