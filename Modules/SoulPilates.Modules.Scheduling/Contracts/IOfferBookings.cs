namespace SoulPilates.Modules.Scheduling.Contracts;

public interface IOfferBookings
{
    Task<List<string?>> PromoCodesAsync(DateTime startUtc, DateTime endUtc, List<string> codes, CancellationToken ct);
}
