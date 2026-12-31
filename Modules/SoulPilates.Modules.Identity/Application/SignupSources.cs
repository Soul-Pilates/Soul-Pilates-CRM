using MongoDB.Driver;
using SoulPilates.Modules.Identity.Contracts;

namespace SoulPilates.Modules.Identity.Application;

internal sealed class SignupSources(IMongoDatabase db) : ISignupSources
{
    private readonly IMongoCollection<CustomerAccount> _accounts = db.GetCollection<CustomerAccount>("CustomerAccounts");

    public Task<List<string?>> ListAsync(DateTime startUtc, DateTime endUtc, CancellationToken ct) =>
        _accounts.Find(a => a.CreatedAt >= startUtc && a.CreatedAt < endUtc)
            .Project(a => a.ReferralSource).ToListAsync(ct);
}
