using MongoDB.Driver;
using SoulPilates.Modules.Memberships.Contracts;

namespace SoulPilates.Modules.Memberships.Application;

internal sealed class PackageProvisioning(IMongoDatabase db) : IPackageProvisioning
{
    private readonly IMongoCollection<ClientPackage> _clientPackages = db.GetCollection<ClientPackage>("ClientPackages");

    public async Task ProvisionAsync(string clientId, string? lineId, Product product, int quantity, decimal lineTotal)
    {
        if (product.Type != "PACKAGE" && product.Type != "FREELANCE_PACKAGE") return;

        var credits = product.Credits > 0 ? product.Credits : 1;
        var validityDays = product.ValidityDays;

        // A single invoice line can carry Quantity > 1 (the POS merges
        // repeat purchases of the same product into one line). Each unit
        // must become its own wallet, otherwise buying "2× Group Package"
        // only activates a single package. Value-per-class is derived from
        // the per-unit price so it stays correct regardless of quantity.
        var units = quantity > 0 ? quantity : 1;
        var perUnitTotal = units > 0 ? lineTotal / units : lineTotal;

        for (var i = 0; i < units; i++)
        {
            var newWallet = new ClientPackage
            {
                ClientId = clientId,
                InvoiceLineId = lineId,
                Format = product.FormatRestriction,
                TotalCredits = credits,
                CreditsRemaining = credits,
                ActivationDate = DateTime.UtcNow,
                // ValidityDays == 0 → open-ended package, no expiry date.
                ExpiryDate = validityDays > 0 ? (DateTime?)DateTime.UtcNow.AddDays(validityDays) : null,
                Status = "ACTIVE",
                FractionalValuePerClass = credits > 0 ? (perUnitTotal / credits) : 0
            };

            await _clientPackages.InsertOneAsync(newWallet);

            // A package with "includes one free private class" grants a separate
            // PRIVATE-format credit, one per package unit, with the same validity
            // window. The instructor who later teaches this private class is paid
            // the SAME per-class commission base as the package's group credits
            // (owner rule): value it at the parent package's per-class value
            // (perUnitTotal / credits), NOT 0 and NOT the private drop-in. A 0
            // here would fall through to the drop-in in PayrollService's commission
            // resolution, over-paying the instructor.
            if (product.IncludesFreePrivateClass)
            {
                await _clientPackages.InsertOneAsync(new ClientPackage
                {
                    ClientId = clientId,
                    InvoiceLineId = lineId,
                    Format = "PRIVATE",
                    TotalCredits = 1,
                    CreditsRemaining = 1,
                    ActivationDate = DateTime.UtcNow,
                    ExpiryDate = validityDays > 0 ? (DateTime?)DateTime.UtcNow.AddDays(validityDays) : null,
                    Status = "ACTIVE",
                    FractionalValuePerClass = credits > 0 ? (perUnitTotal / credits) : 0m,
                    SourceNote = "FREE_PRIVATE:" + lineId,
                });
            }
        }
    }
}
