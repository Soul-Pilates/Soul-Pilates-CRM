using SoulPilates.Core.Entities;

namespace SoulPilates.Core.Interfaces;

/// <summary>
/// Manages the immutable, effective-dated ledger of <see cref="StaffRateRevision"/>
/// rows. The payroll pipeline reads from this service to resolve "what was this
/// instructor's rate sheet on date X" rather than reading the live (mutable)
/// <see cref="Staff"/> document.
///
/// <para>
/// <b>Append-only.</b> Every rate-affecting <c>Staff</c> edit mints a new
/// revision rather than overwriting fields. Bootstrap revisions are emitted
/// lazily — the first time a payroll run is requested for a staff member that
/// has no revision history yet, the service synthesises one from the current
/// live values and marks <c>IsBootstrap=true</c>. This keeps the migration
/// burden zero: old staff rows continue to work, and their first revision
/// appears the moment payroll first touches them.
/// </para>
/// </summary>
public interface IStaffRateRevisionService
{
    /// <summary>
    /// Append a brand-new revision for the given staff member, snapshotting the
    /// current state of all rate-affecting fields. Returns the newly persisted
    /// revision so callers can audit / surface its id. <paramref name="effectiveFrom"/>
    /// defaults to <c>DateTime.UtcNow</c> when null.
    /// </summary>
    Task<StaffRateRevision> AppendRevisionAsync(
        Staff currentStaff,
        DateTime? effectiveFrom = null,
        string? changeNote = null,
        string? createdByUserId = null,
        bool isBootstrap = false);

    /// <summary>
    /// Returns the revision that was in force at <paramref name="asOf"/> for the
    /// given staff. If no revision exists yet, this method <b>lazily synthesises
    /// a bootstrap revision</b> from the current live <see cref="Staff"/> fields
    /// — so callers always receive a valid rate sheet for any historical date.
    /// Returns null only if the staff member does not exist at all.
    /// </summary>
    Task<StaffRateRevision?> ResolveAsOfAsync(string staffId, DateTime asOf);

    /// <summary>
    /// Lists all revisions for a staff member in chronological order
    /// (earliest <c>EffectiveFrom</c> first). Used by the admin rate-history
    /// table on the staff form.
    /// </summary>
    Task<IReadOnlyList<StaffRateRevision>> ListAsync(string staffId);

    /// <summary>
    /// Compares the rate-affecting fields of two <see cref="Staff"/> snapshots and
    /// returns true if anything that would change a payroll calculation has
    /// changed. Used by <c>StaffService.UpdateStaffAsync</c> to decide whether
    /// to append a new revision; non-rate edits (name, photo, bio) do NOT mint
    /// new revisions and do not muddy the rate history.
    /// </summary>
    bool RateFieldsDiffer(Staff before, Staff after);
}
