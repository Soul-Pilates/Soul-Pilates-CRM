using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Entities;

namespace SoulPilates.Services;

public partial class PaymentService
{
    // Correct a mistaken cash confirmation. No money moves at the bank.
    public async Task UndoCashBalanceAsync(string invoiceId, string paymentId, string actorId, string reason)
    {
        if (!ObjectId.TryParse(actorId, out _) || string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
            throw new InvalidOperationException("PAYMENT.INVALID_CORRECTION");
        var order = await Orders.Find(o => o.InvoiceId == invoiceId && o.PaymentId == paymentId &&
            o.Provider == "CASH" && o.Purpose == "BALANCE").SingleOrDefaultAsync();
        if (order?.AttendanceId == null || order.Scope != "booking:" + order.AttendanceId)
            throw new InvalidOperationException("PAYMENT.NOT_CASH_BALANCE");

        // Same lock order as settlement and refunds. Re-read after acquiring both.
        await using var bookingLock = await PaymentLock.TakeAsync(_db, order.Scope);
        await using var invoiceLock = await PaymentLock.TakeAsync(_db, "invoice:" + invoiceId);
        var code = order.OrderCode;
        order = await Orders.Find(o => o.OrderCode == code).SingleAsync();
        if (order.Status == "REVERSED") return;
        if (order.Status != "PAID" || order.Reference != $"cash:{order.OrderCode}")
            throw new InvalidOperationException("PAYMENT.NOT_CASH_BALANCE");
        await PaymentLock.EnsureMovableAsync(_db, order.AttendanceId!);
        var booking = await _attendances.Find(a => a.Id == order.AttendanceId && a.ClientId == order.ClientId).SingleAsync();
        var (invoice, due) = await OutstandingAsync(booking);
        var original = await Ledger.Find(p => p.Id == paymentId && p.InvoiceId == invoiceId).SingleAsync();
        var remainingPaid = invoice.TotalNet - order.Amount;
        if (invoice.Id != invoiceId || due != 0 || remainingPaid <= 0 || order.Amount <= 0 ||
            invoice.RefereePartnerId != null || invoice.Lines[0].ProductTypeSnapshot == "MERCHANDISE" ||
            original.PaymentMethod != "CASH" || original.AmountPaid != order.Amount ||
            original.SettlementReference != "CASH:" + order.Reference ||
            await Ledger.Find(p => p.InvoiceId == invoiceId && p.ReversesPaymentId == paymentId).AnyAsync())
            throw new InvalidOperationException("PAYMENT.BALANCE_CHANGED");

        // Standalone MongoDB: persist the existing reconciliation barrier before
        // touching the ledger. Interrupted writes block further collection.
        order.Status = "APPLYING";
        await SaveAsync(order);
        try
        {
            var reversal = new Payment
            {
                Id = NewId(), InvoiceId = invoiceId, AmountPaid = -order.Amount, PaymentMethod = "CASH",
                ReversesPaymentId = paymentId, ReversalReason = reason, LoggedByUserId = actorId,
                SettlementReference = "UNDO:" + original.SettlementReference
            };
            await Ledger.InsertOneAsync(reversal);
            await _clients.UpdateOneAsync(c => c.Id == invoice.ClientId,
                Builders<Client>.Update.Inc(c => c.LifetimeValue, -order.Amount));
            var updated = await _attendances.UpdateOneAsync(a => a.Id == booking.Id && a.Status == booking.Status,
                Builders<Attendance>.Update.Set(a => a.AmountPaid, remainingPaid).Set(a => a.AmountDueAtStudio, order.Amount));
            var bill = await _invoices.UpdateOneAsync(i => i.Id == invoiceId && i.Status == "PAID",
                Builders<Invoice>.Update.Set(i => i.Status, "PARTIAL"));
            if (updated.MatchedCount != 1 || bill.ModifiedCount != 1)
                throw new InvalidOperationException("PAYMENT.BALANCE_CHANGED");
            await _audit.LogAsync("CASH_BALANCE_REVERSED", "Invoice", invoiceId, invoice.InvoiceNumber,
                before: new { Status = "PAID", totalPaid = invoice.TotalNet },
                after: new { Status = "PARTIAL", totalPaid = remainingPaid },
                metadata: new { paymentId, reversalId = reversal.Id, actorId, reason, order.Amount, order.OrderCode });
        }
        catch
        {
            await FlagAsync(order, "CASH_REVERSAL_INCOMPLETE", order.Amount, order.Reference);
            throw;
        }
        order.Status = "REVERSED";
        await SaveAsync(order);
    }
}
