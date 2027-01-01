using MongoDB.Driver;
using SoulPilates.Modules.Memberships.Contracts;

namespace SoulPilates.Modules.Memberships.Application;

internal sealed class RentalPackages(IMongoDatabase db) : IRentalPackages
{
    private readonly IMongoCollection<ClientPackage> _packages = db.GetCollection<ClientPackage>("ClientPackages");

    public Task<List<RentalPackage>> GetClientPackagesAsync(List<string> clientIds) =>
        ReadPackages(_packages.Find(p => clientIds.Contains(p.ClientId)));

    public Task<List<RentalPackage>> GetPackagesAsync(List<string> packageIds) =>
        ReadPackages(_packages.Find(p => packageIds.Contains(p.Id!)));

    private static Task<List<RentalPackage>> ReadPackages(IFindFluent<ClientPackage, ClientPackage> query) =>
        query.Project(p => new RentalPackage(p.Id!, p.ClientId, p.InvoiceLineId, p.Format, p.TotalCredits,
            p.CreditsRemaining, p.Status, p.ActivationDate, p.ExpiryDate)).ToListAsync();
}
