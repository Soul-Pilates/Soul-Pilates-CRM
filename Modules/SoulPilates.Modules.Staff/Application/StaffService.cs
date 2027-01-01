using SoulPilates.Modules.Staff.Contracts;
using MongoDB.Driver;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SoulPilates.Modules.Staff.Application;

using Staff = SoulPilates.Modules.Staff.Contracts.Staff;

internal sealed class StaffService : IStaffService
{
    private readonly IMongoCollection<Staff> _staff;
    private readonly IClientDirectory _clients;
    private readonly IStaffLogins _logins;
    private readonly IMongoCollection<MonthlyCommissionOverride> _commissionOverrides;
    private readonly IStaffRateRevisionService _revisions;

    public StaffService(IMongoDatabase dbContext, IStaffRateRevisionService revisions,
        IClientDirectory clients, IStaffLogins logins)
    {
        _staff = dbContext.GetCollection<Staff>("Staff");
        _clients = clients;
        _logins = logins;
        _commissionOverrides = dbContext.GetCollection<MonthlyCommissionOverride>("MonthlyCommissionOverrides");
        _revisions = revisions;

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
        return await _staff.Find(Builders<Staff>.Filter.Empty)
            .SortByDescending(s => s.IsActive)
            .ThenBy(s => s.Role)
            .ThenBy(s => s.Name)
            .ToListAsync();
    }

    public async Task<Staff?> GetStaffByIdAsync(string id)
    {
        return await _staff.Find(s => s.Id == id).FirstOrDefaultAsync();
    }

    public async Task<Staff> CreateStaffAsync(Staff staff)
    {
        await _staff.InsertOneAsync(staff);
        await EnsureStudioRentalClientAsync(staff);

        await _revisions.AppendRevisionAsync(
            staff,
            effectiveFrom: staff.CreatedAt == default ? DateTime.UtcNow : staff.CreatedAt,
            changeNote: "Initial staff creation.");

        return staff;
    }

    public async Task UpdateStaffAsync(string id, Staff staff)
    {
        staff.Id = id;
        staff.UpdatedAt = DateTime.UtcNow;

        var existing = await _staff.Find(s => s.Id == id).FirstOrDefaultAsync();
        if (existing is not null)
        {
            if (staff.CreatedAt == default) staff.CreatedAt = existing.CreatedAt;
            if (string.IsNullOrEmpty(staff.UserId)) staff.UserId = existing.UserId;
            if (string.IsNullOrEmpty(staff.PhotoUrl)) staff.PhotoUrl = existing.PhotoUrl;
            if (string.IsNullOrEmpty(staff.StudioRentalClientId)) staff.StudioRentalClientId = existing.StudioRentalClientId;

            if (string.IsNullOrEmpty(staff.Bio)) staff.Bio = existing.Bio;
            if (staff.YearsExperience == 0) staff.YearsExperience = existing.YearsExperience;
            if (staff.Specialties == null || staff.Specialties.Count == 0)
                staff.Specialties = existing.Specialties;
        }

        await EnsureStudioRentalClientAsync(staff);
        await _staff.ReplaceOneAsync(s => s.Id == id, staff);

        var linkedUserId = !string.IsNullOrWhiteSpace(staff.UserId) ? staff.UserId : existing?.UserId;
        await _logins.SyncUserAsync(id, linkedUserId, staff.Name, staff.Role);

        if (existing is not null && _revisions.RateFieldsDiffer(existing, staff))
        {
            await _revisions.AppendRevisionAsync(staff, effectiveFrom: DateTime.UtcNow);
        }
    }

    public async Task UpdateActiveStatusAsync(string id, bool isActive)
    {
        var update = Builders<Staff>.Update
            .Set(s => s.IsActive, isActive)
            .Set(s => s.UpdatedAt, DateTime.UtcNow);

        await _staff.UpdateOneAsync(s => s.Id == id, update);
    }

    public async Task UpdatePhotoUrlAsync(string id, string? photoUrl)
    {
        var update = Builders<Staff>.Update
            .Set(s => s.PhotoUrl, photoUrl)
            .Set(s => s.UpdatedAt, DateTime.UtcNow);
        await _staff.UpdateOneAsync(s => s.Id == id, update);
    }

    public Task<StaffLoginDto> GetLoginStatusAsync(string staffId) => _logins.GetLoginStatusAsync(staffId);
    public Task<StaffLoginDto?> CreateLoginAsync(string staffId, CreateStaffLoginRequest request) =>
        _logins.CreateLoginAsync(staffId, request);
    public Task<StaffLoginDto?> LinkExistingUserAsync(string staffId, LinkStaffLoginRequest request) =>
        _logins.LinkExistingUserAsync(staffId, request);
    public Task<bool> UnlinkLoginAsync(string staffId) => _logins.UnlinkLoginAsync(staffId);
    public Task<StaffLoginDto?> ResetLoginPasswordAsync(string staffId, string newPassword) =>
        _logins.ResetLoginPasswordAsync(staffId, newPassword);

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

        var staff = await _staff.Find(s => s.Id == payload.StaffId).FirstOrDefaultAsync(ct);
        if (staff is not null)
            payload.StaffNameSnapshot = staff.Name ?? string.Empty;

        var existing = await _commissionOverrides
            .Find(o => o.StaffId == payload.StaffId
                    && o.Year == payload.Year
                    && o.Month == payload.Month)
            .FirstOrDefaultAsync(ct);

        if (existing is null)
        {
            payload.Id = null;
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

    private async Task EnsureStudioRentalClientAsync(Staff staff)
    {
        if (!string.Equals(staff.Role, "FREELANCE", StringComparison.OrdinalIgnoreCase))
            return;

        var id = await _clients.EnsureRentalProfileAsync(
            staff.StudioRentalClientId, staff.Id, staff.Name, staff.Email, staff.Phone);
        if (id == staff.StudioRentalClientId) return;

        staff.StudioRentalClientId = id;
        await _staff.UpdateOneAsync(s => s.Id == staff.Id, Builders<Staff>.Update
            .Set(s => s.StudioRentalClientId, id).Set(s => s.UpdatedAt, DateTime.UtcNow));
    }
}
