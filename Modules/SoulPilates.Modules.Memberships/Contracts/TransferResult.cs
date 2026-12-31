namespace SoulPilates.Modules.Memberships.Contracts;

/// <summary>Outcome of <see cref="IWalletService.TransferUnusedCreditsAsync"/>.</summary>
public class TransferResult
{
    public string SourcePackageId { get; set; } = null!;
    public string TargetPackageId { get; set; } = null!;
    public string TargetClientId { get; set; } = null!;
    public int CreditsMoved { get; set; }
    public decimal ValuePerClass { get; set; }
}
