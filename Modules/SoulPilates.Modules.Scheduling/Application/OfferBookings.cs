using MongoDB.Driver;
using SoulPilates.Modules.Scheduling.Contracts;

namespace SoulPilates.Modules.Scheduling.Application;

internal sealed class OfferBookings(IMongoDatabase db) : IOfferBookings
{
    private readonly IMongoCollection<Attendance> _attendances = db.GetCollection<Attendance>("Attendances");

    public Task<List<string?>> PromoCodesAsync(DateTime startUtc, DateTime endUtc, List<string> codes, CancellationToken ct) =>
        _attendances.Find(Builders<Attendance>.Filter.And(
                    Builders<Attendance>.Filter.Gte(a => a.BookedAt, startUtc),
                    Builders<Attendance>.Filter.Lt(a => a.BookedAt, endUtc),
                    Builders<Attendance>.Filter.In(a => a.PromoCode, codes),
                    Builders<Attendance>.Filter.Nin(a => a.Status, new[] { "CANCELLED", "LATE_CANCEL", "RESERVED" })))
                .Project(a => a.PromoCode)
                .ToListAsync(ct);
}
