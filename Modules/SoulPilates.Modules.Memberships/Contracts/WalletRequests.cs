namespace SoulPilates.Modules.Memberships.Contracts;

/// <summary>
/// Request body for <see cref="WalletController.Freeze"/>.
/// Mirrors the field names the admin freeze modal already sends.
/// </summary>
public class FreezePackageRequest
{
    public DateTime? FreezeStartDate { get; set; }
    public int DaysToFreeze { get; set; }
    public string? Reason { get; set; }
}

/// <summary>
/// Request body for <see cref="WalletController.AdjustCredit"/>.
/// </summary>
public class AdjustCreditRequest
{
    /// <summary>Signed integer: positive adds credits, negative removes them.</summary>
    public int Delta { get; set; }

    /// <summary>Mandatory human-readable reason written to the ledger and audit log.</summary>
    public string? Reason { get; set; }

    /// <summary>
    /// The owning client's ID. Required when <see cref="SendNotification"/> is true
    /// so the controller can resolve the client's email address.
    /// </summary>
    public string? ClientId { get; set; }

    /// <summary>When true, the controller dispatches a notification email to the client.</summary>
    public bool SendNotification { get; set; } = false;
}

/// <summary>
/// Request body for <c>PATCH /api/wallet/{packageId}/expiry</c>.
/// </summary>
public class SetExpiryRequest
{
    /// <summary>
    /// The new expiry date in ISO-8601 (UTC). Set to <c>null</c> to remove the
    /// expiry date and make the package open-ended (never expires).
    /// </summary>
    public DateTime? NewExpiry { get; set; }

    /// <summary>Mandatory human-readable reason written to the audit log.</summary>
    public string? Reason { get; set; }
}

/// <summary>
/// Request body for <c>POST /api/wallet/client/{clientId}/grant-package</c> (SPM-89).
/// A directly-granted package is a FREE COMP GRANT — no invoice/payment is created.
/// </summary>
public class GrantPackageRequest
{
    /// <summary>The PACKAGE product to mint the wallet from.</summary>
    public string? ProductId { get; set; }

    /// <summary>Mandatory human-readable reason written to the audit log.</summary>
    public string? Reason { get; set; }
}

/// <summary>Request body for <c>POST /api/wallet/{packageId}/transfer</c>.</summary>
public class TransferPackageRequest
{
    public string? TargetClientId { get; set; }

    /// <summary>Mandatory human-readable reason written to the ledger + audit log.</summary>
    public string? Reason { get; set; }
}
