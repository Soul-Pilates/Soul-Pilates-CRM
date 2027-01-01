using System.Globalization;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Modules.Payments.Contracts;

namespace SoulPilates.Modules.Payments.Application;

internal sealed partial class PaymentService : IGatewayNotifications
{
    private readonly ISePayGateway? _checkoutGateway;

    private async Task<PayOsLink> PresentCheckoutAsync(PayOsAttempt order)
    {
        var link = Present(order);
        if (order.GatewayMethod == null || order.Status != "PENDING") return link;
        var form = await _checkoutGateway!.CheckoutAsync(order);
        return order.GatewayMethod == CheckoutChannel.Napas ? link with { Napas = form } : link with { Card = form };
    }

    public async Task ReceiveGatewayAsync(GatewayNotification data)
    {
        var tx = data.Transaction;
        var invoice = data.Order;
        var napas = invoice.Number.StartsWith("SPN", StringComparison.Ordinal);
        var channel = napas ? CheckoutChannel.Napas : CheckoutChannel.Card;
        var reference = (napas ? "NAPAS:" : "CARD:") + tx.Id;
        var id = data.Type + ":" + tx.Id;
        await using var delivery = await PaymentLock.TakeAsync(_db, "gateway:" + tx.Id);
        var events = _db.GetCollection<BsonDocument>("SePayCardEvents");
        var filter = Builders<BsonDocument>.Filter.Eq("_id", id);
        var update = Builders<BsonDocument>.Update;
        var row = await events.FindOneAndUpdateAsync(filter, update.SetOnInsert("Number", invoice.Number)
            .SetOnInsert("Method", tx.Method).SetOnInsert("ReceivedAt", DateTime.UtcNow).SetOnInsert("Amount", tx.Amount),
            new FindOneAndUpdateOptions<BsonDocument> { IsUpsert = true, ReturnDocument = ReturnDocument.After });
        var code = Regex.IsMatch(invoice.Number, @"\ASP[CN][0-9]{13}\z") ? long.Parse(invoice.Number[3..]) : 0;
        var found = await Orders.Find(x => x.OrderCode == code && x.GatewayMethod == channel && x.Provider == "SEPAY").FirstOrDefaultAsync();
        decimal.TryParse(tx.Amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount);
        var reused = row.GetValue("Method", "CARD").AsString != tx.Method || row["Number"].AsString != invoice.Number || row["Amount"].AsString != tx.Amount;
        if (!reused && row.Contains("Outcome")) return;
        string? reason = reused ? "REFERENCE_REUSED" : "UNMATCHED";
        if (found != null && !reused)
        {
            await using var gate = await PaymentLock.TakeAsync(_db, found.Scope);
            var order = await Orders.Find(x => x.OrderCode == code).FirstAsync();
            if (tx.Method != channel) reason = "GATEWAY_METHOD_MISMATCH";
            else if (data.Type == "TRANSACTION_VOID")
            {
                reason = napas ? "NAPAS_VOID" : "CARD_VOID";
                if (order.Status == "PENDING")
                    await Orders.UpdateOneAsync(x => x.OrderCode == code && x.Status == "PENDING",
                        Builders<PayOsAttempt>.Update.Set(x => x.Status, "REVIEW"));
            }
            else if (tx.Type != "PAYMENT" || tx.Status != "APPROVED" ||
                invoice.Status != "CAPTURED" || tx.Currency != "VND" || invoice.Currency != "VND")
                reason = napas ? "NAPAS_NOT_CAPTURED" : "CARD_NOT_CAPTURED";
            else if (amount != order.Amount || !decimal.TryParse(invoice.Amount, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var total) || total != amount) reason = "AMOUNT_MISMATCH";
            else if (order.Status == "PAID" && order.Reference == reference) reason = null;
            else if (order.Status != "PENDING" || order.ExpiresAt <= DateTime.UtcNow) reason = "LATE_OR_DUPLICATE";
            else
            {
                var claim = await Orders.UpdateOneAsync(x => x.OrderCode == code && x.GatewayMethod == channel && x.Status == "PENDING",
                    Builders<PayOsAttempt>.Update.Set(x => x.Status, "APPLYING").Set(x => x.Reference, reference));
                if (claim.ModifiedCount != 1) throw new InvalidOperationException("GATEWAY.CONFLICT");
                await ApplyAsync(order, "SEPAY", reference);
                reason = order.Status == "PAID" ? null : "SETTLEMENT_INCOMPLETE";
                if (reason != null) // ApplyAsync has already queued the specific failure.
                {
                    await events.UpdateOneAsync(filter, update.Set("Outcome", reason));
                    return;
                }
            }
        }
        if (reason != null)
            await ReviewAsync(new() { Id = $"gateway:{id}:{invoice.Number}", Provider = "SEPAY", Reason = reason,
                Code = invoice.Number, Reference = reference, Amount = amount, Expected = found?.Amount,
                InvoiceId = found?.InvoiceId, AttendanceId = found?.AttendanceId });
        if (!reused) await events.UpdateOneAsync(filter, update.Set("Outcome", reason ?? "PAID"));
    }
}
