namespace SoulPilates.Modules.Memberships.Contracts;

public interface IRetentionPackages
{
    IAsyncEnumerable<ClientPackage> EligibleAsync(int minimumCredits, string tag, CancellationToken ct);
    Task TagSentAsync(string packageId, string tag, CancellationToken ct);
}
