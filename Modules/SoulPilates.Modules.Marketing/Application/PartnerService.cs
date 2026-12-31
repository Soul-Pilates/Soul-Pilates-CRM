using SoulPilates.Modules.Marketing.Contracts;
using MongoDB.Driver;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SoulPilates.Modules.Marketing.Application;

internal sealed class PartnerService : IPartnerService
{
    private readonly IMongoDatabase _context;

    public PartnerService(IMongoDatabase context)
    {
        _context = context;
    }

    public async Task<IEnumerable<Partner>> GetAllPartnersAsync()
    {
        return await _context.GetCollection<Partner>("Partners").Find(_ => true).ToListAsync();
    }

    public async Task<Partner?> GetPartnerByIdAsync(string id)
    {
        return await _context.GetCollection<Partner>("Partners").Find(p => p.Id == id).FirstOrDefaultAsync();
    }

    public async Task<Partner> CreatePartnerAsync(Partner partner)
    {
        ValidateAndCanonicalise(partner);
        await _context.GetCollection<Partner>("Partners").InsertOneAsync(partner);
        return partner;
    }

    public async Task UpdatePartnerAsync(string id, Partner partner)
    {
        partner.Id = id;
        ValidateAndCanonicalise(partner);
        await _context.GetCollection<Partner>("Partners").ReplaceOneAsync(p => p.Id == id, partner);
    }

    public async Task DeletePartnerAsync(string id)
    {
        await _context.GetCollection<Partner>("Partners").DeleteOneAsync(p => p.Id == id);
    }

    /// <summary>
    /// P2-S10: validates tier shape and canonicalises eligibility list. Cheap
    /// admin-form guardrails; the engine is robust against bad data but the
    /// admin should not be able to save it in the first place.
    /// </summary>
    private static void ValidateAndCanonicalise(Partner partner)
    {
        if (partner.CommissionTiers is { Count: > 0 })
        {
            foreach (var tier in partner.CommissionTiers)
            {
                if (tier.MinPackagesQty < 0)
                    throw new InvalidOperationException("Tier MinPackagesQty must be ≥ 0.");
                if (tier.CommissionPercentage < 0 || tier.CommissionPercentage > 1)
                    throw new InvalidOperationException("Tier CommissionPercentage must be between 0 and 1 (e.g. 0.05 for 5%).");
            }
            // Sort ascending so the resolver's "highest matching rung" pick is
            // O(n) over a deterministic order — also keeps the partner-form display tidy.
            partner.CommissionTiers = partner.CommissionTiers
                .OrderBy(t => t.MinPackagesQty)
                .ToList();
        }

        // Canonicalise EligibleProductTypes: trim, upper-case, dedupe, drop blanks.
        if (partner.EligibleProductTypes is { Count: > 0 })
        {
            partner.EligibleProductTypes = partner.EligibleProductTypes
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim().ToUpperInvariant())
                .Distinct()
                .ToList();
        }
        else
        {
            // Null → default to PACKAGE (sheet behaviour).
            partner.EligibleProductTypes = new List<string> { "PACKAGE" };
        }
    }

    public Task<List<Partner>> ByIdsAsync(List<string> ids) =>
        _context.GetCollection<Partner>("Partners").Find(p => ids.Contains(p.Id!)).ToListAsync();
}
