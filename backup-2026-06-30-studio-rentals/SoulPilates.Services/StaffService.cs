using MongoDB.Driver;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SoulPilates.Services;

public class StaffService : IStaffService
{
    private readonly IMongoCollection<Staff> _staff;
    private readonly IMongoCollection<User> _users;
    private readonly IMongoCollection<MonthlyCommissionOverride> _commissionOverrides;
    private readonly IStaffRateRevisionService _revisions;

    public StaffService(MongoDbContext dbContext, IStaffRateRevisionService revisions)
    {
        _staff = dbContext.GetCollection<Staff>("Staff");
        _users = dbContext.GetCollection<User>("Users");
        _commissionOverrides = dbContext.GetCollection<MonthlyCommissionOverride>("MonthlyCommissionOverrides");
        _revisions = revisions;

        // Compound unique index: only one override per staff/year/month.
        var overrideKeys = Builders<MonthlyCommissionOverride>.IndexKeys
            .Ascending(o => o.StaffId)
            .Ascending(o => o.Year)
            .Ascending(o => o.Month);
        _commissionOverrides.Indexes.CreateOne(new CreateIndexModel<MonthlyCommissionOverride>(
            overrideKeys,
            new CreateIndexOptions { Unique = true, Name = "ux_commission_override_staff_ym" }));
    }

    public async Task<IEnumerable<Staff>> GetAllStaffAsync()
    {
        return await _staff.Find(s => s.IsActive).ToListAsync();
    }

    public async Task<Staff?> GetStaffByIdAsync(string id)
    {
        return await _staff.Find(s => s.Id == id).FirstOrDefaultAsync();
    }

    public async Task<Staff> CreateStaffAsync(Staff staff)
    {
        await _staff.InsertOneAsync(staff);

        // Mint the very first rate revision now so we don't have to rely on the
        // payroll-time lazy bootstrap. This makes the rate-history admin view
        // show "created with rate X" cleanly from day one.
        await _revisions.AppendRevisionAsync(
            staff,
            effectiveFrom: staff.CreatedAt == default ? DateTime.UtcNow : staff.CreatedAt,
            changeNote: "Initial staff creation.");

        return staff;
    }

    public async Task UpdateStaffAsync(string id, Staff staff)
    {
        staff.Id = id;
        staff.UpdatedAt = System.DateTime.UtcNow;

        // Preserve server-owned fields that the form payload doesn't carry.
        // This protects against the staff-form "save → upload photo → save"
        // sequence: the second save would otherwise clobber PhotoUrl back to
        // null because the inbound DTO never round-trips it. CreatedAt is
        // immutable by definition and likewise protected.
        var existing = await _staff.Find(s => s.Id == id).FirstOrDefaultAsync();
        if (existing is not null)
        {
            // Preserve server-owned / non-form fields that the staff-form
            // payload never carries. ReplaceOneAsync overwrites the entire
            // document, so anything missing in the inbound DTO gets zeroed
            // or nulled. Each line below protects a field the form doesn't
            // round-trip.

            // Immutable / link fields
            if (staff.CreatedAt == default) staff.CreatedAt = existing.CreatedAt;
            if (string.IsNullOrEmpty(staff.UserId)) staff.UserId = existing.UserId;
            if (string.IsNullOrEmpty(staff.PhotoUrl)) staff.PhotoUrl = existing.PhotoUrl;

            // IsActive: the form never sends it; without this, every save
            // would soft-delete the staff member (bool default = false).
            staff.IsActive = existing.IsActive;

            // Booking-portal profile fields (managed by instructor or admin
            // in a separate editor, not the staff-form commission panel).
            if (string.IsNullOrEmpty(staff.Bio)) staff.Bio = existing.Bio;
            if (staff.YearsExperience == 0) staff.YearsExperience = existing.YearsExperience;
            if (staff.Specialties == null || staff.Specialties.Count == 0)
                staff.Specialties = existing.Specialties;
        }

        await _staff.ReplaceOneAsync(s => s.Id == id, staff);

        // ── Rate-revision bookkeeping ────────────────────────────────────
        // Append a new immutable revision ONLY when a rate-affecting field has
        // changed. This is what makes a later re-run of an old month's payroll
        // honour the original rates: PayrollService.ResolveAsOfAsync walks
        // the revision ledger, so the new revision is invisible to any payroll
        // window that ends before its EffectiveFrom.
        //
        // Non-rate edits (name/photo/bio/contact) silently skip this step so
        // the rate-history admin view stays focused on real economic events.
        if (existing is not null && _revisions.RateFieldsDiffer(existing, staff))
        {
            await _revisions.AppendRevisionAsync(staff, effectiveFrom: DateTime.UtcNow);
        }
    }

    public async Task UpdatePhotoUrlAsync(string id, string? photoUrl)
    {
        var update = Builders<Staff>.Update
            .Set(s => s.PhotoUrl, photoUrl)
            .Set(s => s.UpdatedAt, System.DateTime.UtcNow);
        await _staff.UpdateOneAsync(s => s.Id == id, update);
    }

    // ─── P3-S09b — Login management ──────────────────────────────

    public async Task<StaffLoginDto> GetLoginStatusAsync(string staffId)
    {
        var linkedUser = await _users
            .Find(u => u.StaffId == staffId)
            .FirstOrDefaultAsync();

        return linkedUser is null
            ? new StaffLoginDto { HasLogin = false }
            : new StaffLoginDto
            {
                HasLogin = true,
                UserId = linkedUser.Id,
                Email = linkedUser.Email,
            };
    }

    public async Task<StaffLoginDto?> CreateLoginAsync(string staffId, CreateStaffLoginRequest request)
    {
        // Guard: target Staff must exist. The frontend reaches this
        // endpoint only via the staff-form, but a stale tab or a
        // direct POST shouldn't get away with creating an orphan
        // user.
        var staff = await _staff.Find(s => s.Id == staffId).FirstOrDefaultAsync();
        if (staff is null) return null;

        // Reject blank inputs early — saves a roundtrip + the
        // "duplicate email" path below would silently match the
        // empty-string row.
        if (string.IsNullOrWhiteSpace(request.Email) ||
            string.IsNullOrWhiteSpace(request.Password))
        {
            return null;
        }

        var email = request.Email.Trim().ToLowerInvariant();

        // Guard: refuse to create a duplicate login. The studio owner
        // sees a "Use 'link existing user' instead" hint in the form.
        var existing = await _users.Find(u => u.Email == email).FirstOrDefaultAsync();
        if (existing is not null) return null;

        var newUser = new User
        {
            Name = staff.Name,
            Email = email,
            PasswordHash = PasswordHasher.Hash(request.Password),
            Role = "Instructor",
            StaffId = staffId,
        };
        await _users.InsertOneAsync(newUser);

        // Back-fill Staff.UserId so both sides of the link are in sync.
        var staffUpdate = Builders<Staff>.Update.Set(s => s.UserId, newUser.Id);
        await _staff.UpdateOneAsync(s => s.Id == staffId, staffUpdate);

        return new StaffLoginDto
        {
            HasLogin = true,
            UserId = newUser.Id,
            Email = newUser.Email,
        };
    }

    public async Task<StaffLoginDto?> LinkExistingUserAsync(string staffId, LinkStaffLoginRequest request)
    {
        // Same guard surface as Create: Staff must exist + email
        // must be non-blank.
        var staff = await _staff.Find(s => s.Id == staffId).FirstOrDefaultAsync();
        if (staff is null) return null;
        if (string.IsNullOrWhiteSpace(request.Email)) return null;

        var email = request.Email.Trim().ToLowerInvariant();

        // Eligibility: must be an unlinked staff/admin user (StaffId == null).
        // We do NOT filter on Role == "Instructor" because Admin and SuperAdmin
        // accounts are also in the Users collection and may legitimately be linked
        // to a staff record (e.g. the studio owner's admin account linked to their
        // Owner staff row for payroll). Customer accounts live in the separate
        // CustomerAccounts collection and never appear here, so there's no risk of
        // accidentally linking a customer. The only real guard is that the user
        // must not already be claimed by another Staff row.
        var filter = Builders<User>.Filter.And(
            Builders<User>.Filter.Eq(u => u.Email, email),
            Builders<User>.Filter.Eq(u => u.StaffId, null));

        var user = await _users.Find(filter).FirstOrDefaultAsync();
        if (user is null) return null;

        // Write both sides of the link atomically so neither
        // collection ever ends up with a dangling reference.
        var userUpdate = Builders<User>.Update.Set(u => u.StaffId, staffId);
        await _users.UpdateOneAsync(
            Builders<User>.Filter.Eq(u => u.Id, user.Id),
            userUpdate);

        var staffUpdate = Builders<Staff>.Update.Set(s => s.UserId, user.Id);
        await _staff.UpdateOneAsync(
            Builders<Staff>.Filter.Eq(s => s.Id, staffId),
            staffUpdate);

        return new StaffLoginDto
        {
            HasLogin = true,
            UserId = user.Id,
            Email = user.Email,
        };
    }

    public async Task<bool> UnlinkLoginAsync(string staffId)
    {
        // Find the user linked to this staff row.
        var user = await _users
            .Find(u => u.StaffId == staffId)
            .FirstOrDefaultAsync();
        if (user is null) return false;

        // Clear both sides of the link.
        var clearUserStaffId = Builders<User>.Update.Set(u => u.StaffId, (string?)null);
        await _users.UpdateOneAsync(
            Builders<User>.Filter.Eq(u => u.Id, user.Id),
            clearUserStaffId);

        var clearStaffUserId = Builders<Staff>.Update.Set(s => s.UserId, (string?)null);
        await _staff.UpdateOneAsync(
            Builders<Staff>.Filter.Eq(s => s.Id, staffId),
            clearStaffUserId);

        return true;
    }

    // ── Monthly commission overrides ─────────────────────────────────────

    public async Task<List<MonthlyCommissionOverride>> ListCommissionOverridesAsync(
        string staffId, CancellationToken ct = default)
    {
        return await _commissionOverrides
            .Find(o => o.StaffId == staffId)
            .SortByDescending(o => o.Year)
            .ThenByDescending(o => o.Month)
            .ToListAsync(ct);
    }

    public async Task<MonthlyCommissionOverride> UpsertCommissionOverrideAsync(
        MonthlyCommissionOverride payload, CancellationToken ct = default)
    {
        if (payload.Month < 1 || payload.Month > 12)
            throw new InvalidOperationException("Month must be between 1 and 12.");
        if (payload.Year < 2000 || payload.Year > 2100)
            throw new InvalidOperationException("Year is out of range.");

        // Snapshot the staff name at write-time so the override row is self-describing.
        var staff = await _staff.Find(s => s.Id == payload.StaffId).FirstOrDefaultAsync(ct);
        if (staff is not null)
            payload.StaffNameSnapshot = staff.Name ?? string.Empty;

        // Upsert keyed on (StaffId, Year, Month).
        var existing = await _commissionOverrides
            .Find(o => o.StaffId == payload.StaffId
                    && o.Year == payload.Year
                    && o.Month == payload.Month)
            .FirstOrDefaultAsync(ct);

        if (existing is null)
        {
            payload.Id = null; // let MongoDB assign
            payload.CreatedAt = DateTime.UtcNow;
            payload.UpdatedAt = DateTime.UtcNow;
            await _commissionOverrides.InsertOneAsync(payload, cancellationToken: ct);
        }
        else
        {
            payload.Id = existing.Id;
            payload.CreatedAt = existing.CreatedAt;
            payload.UpdatedAt = DateTime.UtcNow;
            await _commissionOverrides.ReplaceOneAsync(
                o => o.Id == existing.Id, payload, cancellationToken: ct);
        }

        return payload;
    }

    public async Task DeleteCommissionOverrideAsync(string id, CancellationToken ct = default)
    {
        await _commissionOverrides.DeleteOneAsync(o => o.Id == id, ct);
    }
}
