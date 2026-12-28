using MongoDB.Driver;
using SoulPilates.Modules.Scheduling.Contracts;

namespace SoulPilates.Modules.Scheduling.Application;

internal sealed class CheckoutBookings(IMongoDatabase db) : ICheckoutBookings
{
    private readonly IMongoCollection<Attendance> _attendances = db.GetCollection<Attendance>("Attendances");

    public async Task<Attendance?> FindAsync(string? attendanceId) =>
        await _attendances.Find(a => a.Id == attendanceId).FirstOrDefaultAsync();

    public async Task<Attendance?> FindOwnedAsync(string? attendanceId, string clientId) =>
        await _attendances.Find(a => a.Id == attendanceId && a.ClientId == clientId).FirstOrDefaultAsync();

    public async Task<CalendarSession?> SessionAsync(string? id) =>
        await db.GetCollection<CalendarSession>("CalendarSessions").Find(s => s.Id == id).FirstOrDefaultAsync();

    public async Task<ClassBlueprint?> BlueprintAsync(string id) =>
        await db.GetCollection<ClassBlueprint>("ClassBlueprints").Find(b => b.Id == id).FirstOrDefaultAsync();

    public async Task<bool> ClaimAsync(Attendance reserved, DateTime expiry, string method, decimal due)
    {
        var result = await _attendances.UpdateOneAsync(a => a.Id == reserved.Id && a.Status == "RESERVED" &&
            a.Quantity == reserved.Quantity && a.ReservedAt == reserved.ReservedAt,
            Builders<Attendance>.Update.Set(a => a.CheckoutExpiresAt, expiry)
                .Set(a => a.PaymentMethod, method).Set(a => a.AmountDueAtStudio, due));
        return result.MatchedCount == 1;
    }

    public async Task<bool> PromoteAsync(string id, string method, int quantity, string sessionId, string? stripeReference)
    {
        var result = await _attendances.UpdateOneAsync(a => a.Id == id && a.Status == "RESERVED" &&
            a.PaymentMethod == method && a.Quantity == quantity && a.CalendarSessionId == sessionId,
            Builders<Attendance>.Update.Set(a => a.Status, "BOOKED").Set(a => a.PackageInstanceId, null)
                .Set(a => a.StripePaymentIntentId, stripeReference));
        return result.ModifiedCount == 1;
    }

    public Task RecordMethodAsync(string id, string method, decimal due, string? packageId = null)
    {
        var update = Builders<Attendance>.Update.Set(a => a.PaymentMethod, method)
            .Set(a => a.AmountPaid, 0m).Set(a => a.AmountDueAtStudio, due);
        if (method == "PACKAGE_CREDIT") update = update.Set(a => a.PackageInstanceId, packageId);
        return _attendances.UpdateOneAsync(a => a.Id == id, update);
    }

    public Task ClearReservedMethodAsync(Attendance attendance) =>
        _attendances.UpdateOneAsync(a => a.Id == attendance.Id && a.Status == "RESERVED" &&
            a.PaymentMethod == attendance.PaymentMethod,
            Builders<Attendance>.Update.Unset(a => a.PaymentMethod).Unset(a => a.AmountDueAtStudio));

    public Task ConfirmAsync(string id) => _attendances.UpdateOneAsync(a => a.Id == id,
        Builders<Attendance>.Update.Set(a => a.Status, "BOOKED"));

    public async Task<bool> RestoreBalanceAsync(Attendance booking, decimal paid, decimal due) =>
        (await _attendances.UpdateOneAsync(a => a.Id == booking.Id && a.Status == booking.Status,
            Builders<Attendance>.Update.Set(a => a.AmountPaid, paid).Set(a => a.AmountDueAtStudio, due))).MatchedCount == 1;
}
