namespace SoulPilates.Modules.Memberships.Contracts;

public interface IPackageProvisioning
{
    Task ProvisionAsync(string clientId, string? lineId, Product product, int quantity, decimal lineTotal);
}
