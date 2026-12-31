using MongoDB.Driver;
using SoulPilates.Modules.Scheduling.Contracts;

namespace SoulPilates.Modules.Scheduling.Application;

internal sealed class InvoiceBookings(IMongoDatabase db) : IInvoiceBookings
{
    private readonly IMongoCollection<Attendance> _attendances = db.GetCollection<Attendance>("Attendances");

    public Task<bool> RequiresOnlineCheckoutAsync(List<string> ids, bool includeReserved) =>
        _attendances.Find(a => ids.Contains(a.Id!) && ((includeReserved && a.Status == "RESERVED") ||
            a.PaymentMethod == "SEPAY_DEPOSIT" || a.PaymentMethod == "PAYOS_DEPOSIT" || a.PaymentMethod == "STRIPE_DEPOSIT" ||
            a.PaymentMethod == "SEPAY_FULL" || a.PaymentMethod == "PAYOS_FULL" || a.PaymentMethod == "STRIPE_FULL")).AnyAsync();

    public Task<bool> IsOnlineDepositAsync(string attendanceId, string clientId) =>
            _attendances.Find(a => a.Id == attendanceId && a.ClientId == clientId &&
                (a.PaymentMethod == "SEPAY_DEPOSIT" || a.PaymentMethod == "PAYOS_DEPOSIT" || a.PaymentMethod == "STRIPE_DEPOSIT")).AnyAsync();

    public Task SyncPaymentAsync(string attendanceId, decimal paid, decimal due) =>
        _attendances.UpdateOneAsync(a => a.Id == attendanceId, Builders<Attendance>.Update
            .Set(a => a.AmountPaid, paid).Set(a => a.AmountDueAtStudio, due));
}
