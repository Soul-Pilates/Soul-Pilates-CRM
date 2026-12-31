using MongoDB.Driver;
using SoulPilates.Modules.Payments.Contracts;

namespace SoulPilates.Modules.Payments.Application;

internal sealed class BookingPayments(IMongoDatabase db) : IBookingPayments
{
    public async Task<IAsyncDisposable> TakeAsync(string scope) => await PaymentLock.TakeAsync(db, scope);
    public Task EnsureMovableAsync(string attendanceId) => PaymentLock.EnsureMovableAsync(db, attendanceId);
    public decimal DuoAwareTotal(string? format, decimal dropIn, int seats, decimal privateDuoPrice) =>
        PaymentService.DuoAwareTotal(format, dropIn, seats, privateDuoPrice);
}
