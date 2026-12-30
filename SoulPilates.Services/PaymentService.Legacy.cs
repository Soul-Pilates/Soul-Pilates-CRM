using MongoDB.Driver;
using SoulPilates.Core.Entities;

namespace SoulPilates.Services;

public partial class PaymentService
{
    // Only called after Stripe's webhook signature validates. A package invoice ID
    // from metadata alone cannot prove which old session the studio created.
    private async Task LegacyAsync(string? pi, string? sessionId, bool paid, decimal amount, string currency,
        IDictionary<string, string>? metadata)
    {
        var record = sessionId != null
            ? await _payments.Find(x => x.StripeCheckoutSessionId == sessionId).FirstOrDefaultAsync()
            : string.IsNullOrWhiteSpace(pi) ? null : await _payments.Find(x => x.StripePaymentIntentId == pi).FirstOrDefaultAsync();
        string? Meta(string name) => metadata != null && metadata.TryGetValue(name, out var v) ? v : null;
        if (record != null && record.Status == "SUCCEEDED" && record.StripePaymentIntentId == pi) return;
        if (sessionId == null && record == null && Meta("attendanceId") is { } id &&
            MongoDB.Bson.ObjectId.TryParse(id, out _) &&
            await _payments.Find(x => x.AttendanceId == id && x.StripeCheckoutSessionId != null).AnyAsync())
            return; // embedded checkout: wait for the session event, not PI metadata
        if (record != null && paid && !string.IsNullOrEmpty(pi) && !pi.Contains("mock") &&
            record.PaymentMethod == "STRIPE" && record.Amount == amount && amount > 0 && record.Currency == "VND" &&
            currency?.ToUpperInvariant() == "VND" && record.PaymentType is "DEPOSIT" or "FULL" &&
            (record.StripePaymentIntentId == null || record.StripePaymentIntentId == pi) &&
            (Meta("attendanceId") == null || Meta("attendanceId") == record.AttendanceId) &&
            Meta("kind") is null or "attendance_booking")
        {
            var scope = "booking:" + record.AttendanceId;
            await using var gate = await PaymentLock.TakeAsync(_db, scope);
            record = await _payments.Find(x => x.Id == record.Id).FirstAsync();
            if (record.Status == "SUCCEEDED" && record.StripePaymentIntentId == pi) return;
            var a = await _attendances.Find(x => x.Id == record.AttendanceId).FirstOrDefaultAsync();
            var s = a == null ? null : await _sessions.Find(x => x.Id == a.CalendarSessionId).FirstOrDefaultAsync();
            if (record.Status == "PENDING" && a?.Status == "RESERVED" && a.ClientId == record.ClientId &&
                s?.DropInPrice is > 0 && a.PaymentMethod == "STRIPE_" + record.PaymentType &&
                a.AmountDueAtStudio is >= 0 && (record.PaymentType == "DEPOSIT") == (a.AmountDueAtStudio > 0) &&
                !await Orders.Find(x => x.Scope == scope).AnyAsync())
            {
                var expiry = (a.ReservedAt ?? a.BookedAt).AddMinutes((await _settingsService.GetAsync()).ReservationExpiryMinutes);
                var order = NewOrder(scope, record.PaymentType, a.ClientId, amount, expiry);
                order.AttendanceId = a.Id;
                order.PaymentId = record.Id!;
                order.Quantity = a.Quantity;
                order.Gross = s.DropInPrice.Value * a.Quantity;
                order.Fee = amount + a.AmountDueAtStudio.Value - order.Gross;
                if (order.Fee >= 0 && expiry > DateTime.UtcNow)
                {
                    order.Status = "APPLYING";
                    order.Provider = "STRIPE";
                    await Orders.InsertOneAsync(order);
                    await ApplyAsync(order, "STRIPE", pi);
                    return;
                }
            }
        }
        await ReviewAsync(new PaymentReview
        {
            Id = "stripe:" + (sessionId ?? pi), Provider = "STRIPE", Reason = "UNMATCHED_OR_STALE",
            InvoiceId = Meta("invoiceId"), AttendanceId = record?.AttendanceId ?? Meta("attendanceId"),
            Amount = amount, Expected = record?.Amount, Reference = pi
        });
    }
}
