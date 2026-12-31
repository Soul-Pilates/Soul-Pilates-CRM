using MongoDB.Driver;
using SoulPilates.Modules.Accounting.Contracts;

namespace SoulPilates.Modules.Accounting.Application;

internal sealed class StripeOwnerQuery(IMongoDatabase db) : IStripeOwnerQuery
{
    public Task<long> CountActiveRecipientsAsync(CancellationToken ct) =>
        db.GetCollection<OwnerProfile>("OwnerProfiles").CountDocumentsAsync(
            owner => owner.ReceivesStripePayouts == true && owner.IsActiveOwner == true, cancellationToken: ct);
}
