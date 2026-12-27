namespace SoulPilates.Modules.Administration.Contracts;

public interface IStripeOwnerQuery
{
    Task<long> CountActiveRecipientsAsync(CancellationToken ct);
}
