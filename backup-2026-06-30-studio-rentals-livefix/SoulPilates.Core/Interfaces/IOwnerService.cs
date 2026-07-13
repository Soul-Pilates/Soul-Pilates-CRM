using SoulPilates.Core.Entities;

namespace SoulPilates.Core.Interfaces;

/// <summary>
/// View-projection that joins an <see cref="OwnerProfile"/> with its parent <see cref="Staff"/>
/// row so the admin UI can render name/email without a separate fetch.
/// </summary>
public class OwnerView
{
    public string ProfileId { get; set; } = string.Empty;
    public string StaffId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? BankName { get; set; }
    public string? BankAccountNumber { get; set; }
    public decimal EquitySharePercentage { get; set; }
    public bool ReceivesStripePayouts { get; set; }
    public bool IsActiveOwner { get; set; }
    public string Note { get; set; } = string.Empty;
}

/// <summary>
/// Payload accepted by <see cref="IOwnerService.UpsertAsync"/>. Bundles staff-table
/// fields (Name/Email/Phone/Bank) with profile-table fields (Equity etc.) so the
/// caller doesn't have to do two round-trips.
/// </summary>
public class OwnerUpsertRequest
{
    /// <summary>Existing profile id when editing; empty/null when creating.</summary>
    public string? ProfileId { get; set; }
    /// <summary>Existing Staff id when editing; empty/null when creating a new Staff row.</summary>
    public string? StaffId { get; set; }

    public string Name { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? BankName { get; set; }
    public string? BankAccountNumber { get; set; }

    public decimal EquitySharePercentage { get; set; }
    public bool ReceivesStripePayouts { get; set; }
    public bool IsActiveOwner { get; set; } = true;
    public string Note { get; set; } = string.Empty;
}

/// <summary>
/// CRUD + invariant enforcement for the owner roster (P2-S02).
/// Owners are <c>Staff</c> rows with <c>Role="OWNER"</c> plus a sidecar
/// <see cref="OwnerProfile"/>. This service is the only sanctioned write path
/// for that pair so the join stays consistent.
/// </summary>
public interface IOwnerService
{
    /// <summary>Returns all owners (active and inactive) joined with Staff fields, sorted by Name.</summary>
    Task<List<OwnerView>> ListAsync(CancellationToken ct = default);

    /// <summary>Returns a single owner by ProfileId.</summary>
    Task<OwnerView?> GetAsync(string profileId, CancellationToken ct = default);

    /// <summary>
    /// Upserts an owner. Creates the underlying <see cref="Staff"/> row if no <c>StaffId</c>
    /// is supplied. Validates the equity-sum-to-100 invariant across all active owners
    /// before writing. Throws <see cref="InvalidOperationException"/> on violation.
    /// </summary>
    Task<OwnerView> UpsertAsync(OwnerUpsertRequest request, CancellationToken ct = default);

    /// <summary>
    /// Deletes the <see cref="OwnerProfile"/>. The parent <see cref="Staff"/> row is
    /// preserved (so payroll history stays intact); admin can manually archive Staff if desired.
    /// </summary>
    Task DeleteAsync(string profileId, CancellationToken ct = default);

    /// <summary>
    /// First-run seed: if no <see cref="OwnerProfile"/> rows exist anywhere in the
    /// collection, creates Santino 49% + Tuan 51% (matching the studio's actual
    /// ownership). No-op if any rows are present — never overwrites real data.
    /// Idempotent and safe to call on every app start.
    /// </summary>
    Task SeedDefaultsIfEmptyAsync(CancellationToken ct = default);
}
