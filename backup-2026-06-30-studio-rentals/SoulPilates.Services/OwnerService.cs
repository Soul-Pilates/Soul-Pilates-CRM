using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

/// <summary>
/// Mongo-backed implementation of <see cref="IOwnerService"/>.
///
/// Owners live as a (<c>Staff</c>, <c>OwnerProfile</c>) pair: <c>Staff</c> carries the
/// generic identity fields (name / email / bank); <c>OwnerProfile</c> carries the
/// equity + payout-routing fields. This service is the only sanctioned writer for
/// the pair — keeping that contract avoids drift where one side updates without the other.
/// </summary>
public class OwnerService : IOwnerService
{
    private const string OwnerProfilesCollection = "OwnerProfiles";
    private const string StaffCollection = "Staff";
    private const decimal EquityTolerance = 0.01m;

    private readonly IMongoCollection<OwnerProfile> _profiles;
    private readonly IMongoCollection<Staff> _staff;

    public OwnerService(MongoDbContext db)
    {
        _profiles = db.GetCollection<OwnerProfile>(OwnerProfilesCollection);
        _staff = db.GetCollection<Staff>(StaffCollection);

        // Unique index on StaffId — at most one OwnerProfile per Staff row.
        // Catches a class of race-condition bugs (two admins promoting the same
        // staff to owner concurrently) at the storage layer.
        var keys = Builders<OwnerProfile>.IndexKeys.Ascending(p => p.StaffId);
        var opts = new CreateIndexOptions { Unique = true, Name = "ux_staff_id" };
        _profiles.Indexes.CreateOne(new CreateIndexModel<OwnerProfile>(keys, opts));
    }

    public async Task<List<OwnerView>> ListAsync(CancellationToken ct = default)
    {
        var profiles = await _profiles
            .Find(FilterDefinition<OwnerProfile>.Empty)
            .ToListAsync(ct);

        if (profiles.Count == 0) return new List<OwnerView>();

        // Pull all referenced Staff rows in one round-trip — typical case is 2-3 owners
        // so the IN query is trivial and joining client-side is faster than $lookup.
        var staffIds = profiles.Select(p => p.StaffId).ToList();
        var staff = await _staff
            .Find(s => staffIds.Contains(s.Id))
            .ToListAsync(ct);
        var staffById = staff.ToDictionary(s => s.Id, s => s);

        return profiles
            .Select(p => MapToView(p, staffById.GetValueOrDefault(p.StaffId)))
            .OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<OwnerView?> GetAsync(string profileId, CancellationToken ct = default)
    {
        var profile = await _profiles.Find(p => p.Id == profileId).FirstOrDefaultAsync(ct);
        if (profile is null) return null;

        var staff = await _staff.Find(s => s.Id == profile.StaffId).FirstOrDefaultAsync(ct);
        return MapToView(profile, staff);
    }

    public async Task<OwnerView> UpsertAsync(OwnerUpsertRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            throw new InvalidOperationException("Owner name is required.");
        if (request.EquitySharePercentage < 0 || request.EquitySharePercentage > 100)
            throw new InvalidOperationException($"Equity must be between 0 and 100; got {request.EquitySharePercentage}.");

        // Resolve or create the parent Staff row first so we never have a profile
        // pointing at nothing.
        var staff = await ResolveOrCreateStaffAsync(request, ct);

        // Resolve or create the profile.
        OwnerProfile profile;
        bool isNew;
        if (!string.IsNullOrWhiteSpace(request.ProfileId))
        {
            var existing = await _profiles.Find(p => p.Id == request.ProfileId).FirstOrDefaultAsync(ct);
            profile = existing ?? new OwnerProfile { StaffId = staff.Id! };
            isNew = existing is null;
        }
        else
        {
            // Idempotency: if a profile already exists for this Staff, edit it
            // instead of inserting a duplicate (which would also violate the unique index).
            var existing = await _profiles.Find(p => p.StaffId == staff.Id).FirstOrDefaultAsync(ct);
            profile = existing ?? new OwnerProfile { StaffId = staff.Id! };
            isNew = existing is null;
        }

        profile.StaffId = staff.Id!;
        profile.EquitySharePercentage = request.EquitySharePercentage;
        profile.ReceivesStripePayouts = request.ReceivesStripePayouts;
        profile.IsActiveOwner = request.IsActiveOwner;
        profile.Note = request.Note ?? string.Empty;
        profile.UpdatedAt = DateTime.UtcNow;
        if (isNew) profile.CreatedAt = DateTime.UtcNow;

        // Validate the active-owners equity-sum invariant *before* writing.
        // We compute the post-write state by replacing the matching row in memory.
        await ValidateActiveEquitySumAsync(profile, isNew, ct);

        if (isNew)
        {
            await _profiles.InsertOneAsync(profile, cancellationToken: ct);
        }
        else
        {
            await _profiles.ReplaceOneAsync(p => p.Id == profile.Id, profile, cancellationToken: ct);
        }

        return MapToView(profile, staff);
    }

    public async Task DeleteAsync(string profileId, CancellationToken ct = default)
    {
        // We do NOT cascade-delete the Staff row: payroll/expense history may
        // still reference it. Admin can archive Staff manually if desired.
        await _profiles.DeleteOneAsync(p => p.Id == profileId, ct);
    }

    public async Task SeedDefaultsIfEmptyAsync(CancellationToken ct = default)
    {
        var any = await _profiles.Find(FilterDefinition<OwnerProfile>.Empty).AnyAsync(ct);
        if (any) return;

        // First-run seed mirroring the actual studio ownership (Q1 default per SOW §22).
        // Owner can edit / replace via the admin UI immediately — this is just a
        // friendly starting state, never an enforced policy.
        await UpsertAsync(new OwnerUpsertRequest
        {
            Name = "Santino",
            EquitySharePercentage = 49,
            IsActiveOwner = true,
            Note = "Seeded default — please edit with real details.",
        }, ct);

        await UpsertAsync(new OwnerUpsertRequest
        {
            Name = "Tuan",
            EquitySharePercentage = 51,
            IsActiveOwner = true,
            Note = "Seeded default — please edit with real details.",
        }, ct);
    }

    // ── Helpers ────────────────────────────────────────────────────────────

    private async Task<Staff> ResolveOrCreateStaffAsync(OwnerUpsertRequest request, CancellationToken ct)
    {
        // Edit path: caller provided a StaffId, optionally update the basic fields too
        // so the admin can rename "Santino" → "Santino M." in one save.
        if (!string.IsNullOrWhiteSpace(request.StaffId))
        {
            var existing = await _staff.Find(s => s.Id == request.StaffId).FirstOrDefaultAsync(ct);
            if (existing is null)
                throw new InvalidOperationException($"Staff {request.StaffId} not found.");

            existing.Name = request.Name;
            existing.Role = "OWNER";
            existing.Email = request.Email;
            existing.Phone = request.Phone;
            existing.BankName = request.BankName;
            existing.BankAccountNumber = request.BankAccountNumber;
            existing.IsActive = request.IsActiveOwner; // keep Staff.IsActive in sync with the profile flag
            existing.UpdatedAt = DateTime.UtcNow;
            await _staff.ReplaceOneAsync(s => s.Id == existing.Id, existing, cancellationToken: ct);
            return existing;
        }

        // Create path: spin up a fresh Staff row. Owners aren't on commission so
        // we leave the payroll fields at their default (FIXED_SALARY model implies
        // "no auto-payroll", which is correct — owner pay flows via OwnerDistribution).
        var fresh = new Staff
        {
            Name = request.Name,
            Role = "OWNER",
            Email = request.Email,
            Phone = request.Phone,
            BankName = request.BankName,
            BankAccountNumber = request.BankAccountNumber,
            CommissionModel = "FIXED_SALARY",
            IsActive = request.IsActiveOwner,
        };
        await _staff.InsertOneAsync(fresh, cancellationToken: ct);
        return fresh;
    }

    /// <summary>
    /// Computes the post-write sum of <see cref="OwnerProfile.EquitySharePercentage"/>
    /// across all <see cref="OwnerProfile.IsActiveOwner"/>=true rows and throws if it
    /// deviates from 100 by more than <see cref="EquityTolerance"/>.
    ///
    /// <para>
    /// Skips validation when:
    /// <list type="bullet">
    ///   <item>The row being written is inactive (it can't violate the active-pool sum).</item>
    ///   <item>It's a SeedDefaults insert during which we know the partial state (e.g. only Santino exists at 49)
    ///         is intentional — the second seed call brings it to 100. We detect this by allowing
    ///         in-flight intermediate states only when no other active rows exist yet.</item>
    /// </list>
    /// </para>
    /// </summary>
    private async Task ValidateActiveEquitySumAsync(OwnerProfile incoming, bool isNew, CancellationToken ct)
    {
        if (!incoming.IsActiveOwner)
        {
            // Inactive rows don't participate. The remaining active rows must already sum
            // to 100 in steady state; we don't re-validate them on every inactive write.
            return;
        }

        // Pull all currently-active profiles and overlay the incoming row.
        var activeProfiles = await _profiles
            .Find(p => p.IsActiveOwner)
            .ToListAsync(ct);

        decimal sum = 0;
        bool replaced = false;
        foreach (var p in activeProfiles)
        {
            if (!isNew && p.Id == incoming.Id)
            {
                sum += incoming.EquitySharePercentage;
                replaced = true;
            }
            else
            {
                sum += p.EquitySharePercentage;
            }
        }
        if (isNew || !replaced)
        {
            // New row not yet in the persisted set; add its share.
            sum += incoming.EquitySharePercentage;
        }

        // First-row insert allowance: if this row is the only active owner so far
        // and its share is < 100, we permit the partial state on the assumption that
        // the admin will add more rows. The dashboard surfaces the imbalance loudly.
        var activeCount = activeProfiles.Count(p => p.IsActiveOwner) + (isNew ? 1 : 0);
        if (activeCount <= 1 && sum <= 100m + EquityTolerance)
        {
            return;
        }

        if (Math.Abs(sum - 100m) > EquityTolerance)
        {
            throw new InvalidOperationException(
                $"Active owner equity must sum to 100. After this change the sum would be {sum}. " +
                "Edit other owners to compensate, or mark this owner inactive.");
        }
    }

    private static OwnerView MapToView(OwnerProfile profile, Staff? staff)
    {
        return new OwnerView
        {
            ProfileId = profile.Id ?? string.Empty,
            StaffId = profile.StaffId,
            Name = staff?.Name ?? "(deleted)",
            Email = staff?.Email,
            Phone = staff?.Phone,
            BankName = staff?.BankName,
            BankAccountNumber = staff?.BankAccountNumber,
            EquitySharePercentage = profile.EquitySharePercentage,
            ReceivesStripePayouts = profile.ReceivesStripePayouts,
            IsActiveOwner = profile.IsActiveOwner,
            Note = profile.Note,
        };
    }
}
