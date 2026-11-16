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
    private readonly IMongoCollection<Client> _clients;
    private readonly IMongoCollection<User> _users;
    private readonly IMongoCollection<MonthlyCommissionOverride> _commissionOverrides;
    private readonly IStaffRateRevisionService _revisions;

    public StaffService(MongoDbContext dbContext, IStaffRateRevisionService revisions)
    {
        _staff = dbContext.GetCollection<Staff>("Staff");
        _clients = dbContext.GetCollection<Client>("Clients");
        _users = dbContext.GetCollection<User>("Users");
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
        if (string.IsNullOrWhiteSpace(linkedUserId))
        {
            linkedUserId = await _users
                .Find(u => u.StaffId == id)
                .Project(u => u.Id)
                .FirstOrDefaultAsync();
        }
        if (!string.IsNullOrWhiteSpace(linkedUserId))
        {
            await _users.UpdateOneAsync(
                u => u.Id == linkedUserId,
                Builders<User>.Update
                    .Set(u => u.StaffId, id)
                    .Set(u => u.Role, MapStaffRoleToUserRole(staff.Role))
                    .Set(u => u.Name, staff.Name));
        }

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

    public async Task<StaffLoginDto> GetLoginStatusAsync(string staffId)
    {
        var staff = await _staff.Find(s => s.Id == staffId).FirstOrDefaultAsync();
        var linkedUserId = staff?.UserId;
        var linkedUser = await _users
            .Find(u => u.StaffId == staffId || (!string.IsNullOrWhiteSpace(linkedUserId) && u.Id == linkedUserId))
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
        var staff = await _staff.Find(s => s.Id == staffId).FirstOrDefaultAsync();
        if (staff is null) return null;

        if (string.IsNullOrWhiteSpace(request.Email) ||
            string.IsNullOrWhiteSpace(request.Password))
        {
            return null;
        }

        var email = request.Email.Trim().ToLowerInvariant();
        var existing = await _users.Find(u => u.Email == email).FirstOrDefaultAsync();
        if (existing is not null) return null;

        var newUser = new User
        {
            Name = staff.Name,
            Email = email,
            PasswordHash = PasswordHasher.Hash(request.Password),
            Role = MapStaffRoleToUserRole(staff.Role),
            StaffId = staffId,
            MustChangePassword = true,
        };
        await _users.InsertOneAsync(newUser);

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
        var staff = await _staff.Find(s => s.Id == staffId).FirstOrDefaultAsync();
        if (staff is null) return null;
        if (string.IsNullOrWhiteSpace(request.Email)) return null;

        var email = request.Email.Trim().ToLowerInvariant();
        var filter = Builders<User>.Filter.And(
            Builders<User>.Filter.Eq(u => u.Email, email),
            Builders<User>.Filter.Eq(u => u.StaffId, null));

        var user = await _users.Find(filter).FirstOrDefaultAsync();
        if (user is null) return null;

        var userUpdate = Builders<User>.Update
            .Set(u => u.StaffId, staffId)
            .Set(u => u.Role, MapStaffRoleToUserRole(staff.Role));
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
        var staff = await _staff.Find(s => s.Id == staffId).FirstOrDefaultAsync();
        var linkedUserId = staff?.UserId;
        var user = await _users
            .Find(u => u.StaffId == staffId || (!string.IsNullOrWhiteSpace(linkedUserId) && u.Id == linkedUserId))
            .FirstOrDefaultAsync();
        if (user is null) return false;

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

    public async Task<StaffLoginDto?> ResetLoginPasswordAsync(string staffId, string newPassword)
    {
        var staff = await _staff.Find(s => s.Id == staffId).FirstOrDefaultAsync();
        var linkedUserId = staff?.UserId;
        var user = await _users
            .Find(u => u.StaffId == staffId || (!string.IsNullOrWhiteSpace(linkedUserId) && u.Id == linkedUserId))
            .FirstOrDefaultAsync();
        if (user is null) return null;

        var update = Builders<User>.Update
            .Set(u => u.PasswordHash, PasswordHasher.Hash(newPassword))
            .Set(u => u.MustChangePassword, true)
            .Set(u => u.UpdatedAt, DateTime.UtcNow);
        await _users.UpdateOneAsync(Builders<User>.Filter.Eq(u => u.Id, user.Id), update);

        return new StaffLoginDto
        {
            HasLogin = true,
            UserId = user.Id,
            Email = user.Email,
        };
    }

    private static string MapStaffRoleToUserRole(string? staffRole)
    {
        return (staffRole ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "RECEPTIONIST" => "Receptionist",
            "INSTRUCTOR" => "Instructor",
            "HEADINSTRUCTOR" => "HeadInstructor",
            "MANAGER" => "Manager",
            "OWNER" => "Owner",
            "ACCOUNTANT" => "Accountant",
            "SUPERADMIN" => "SuperAdmin",
            "FREELANCE" => "Freelance",
            _ => "Instructor",
        };
    }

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

        Client? linkedClient = null;
        if (!string.IsNullOrWhiteSpace(staff.StudioRentalClientId))
        {
            linkedClient = await _clients.Find(c => c.Id == staff.StudioRentalClientId).FirstOrDefaultAsync();
        }

        if (linkedClient is null)
        {
            linkedClient = new Client
            {
                FullName = staff.Name,
                Email = staff.Email,
                PhoneNumber = staff.Phone,
                ContactPlatform = "NONE",
                CountryOfOrigin = "Vietnam",
                IsStudioRentalProfile = true,
                StudioRentalStaffId = staff.Id,
            };
            await _clients.InsertOneAsync(linkedClient);
            staff.StudioRentalClientId = linkedClient.Id;
            await _staff.UpdateOneAsync(
                s => s.Id == staff.Id,
                Builders<Staff>.Update
                    .Set(s => s.StudioRentalClientId, linkedClient.Id)
                    .Set(s => s.UpdatedAt, DateTime.UtcNow));
        }
        else
        {
            await _clients.UpdateOneAsync(
                c => c.Id == linkedClient.Id,
                Builders<Client>.Update
                    .Set(c => c.FullName, staff.Name)
                    .Set(c => c.Email, staff.Email)
                    .Set(c => c.PhoneNumber, staff.Phone)
                    .Set(c => c.IsStudioRentalProfile, true)
                    .Set(c => c.StudioRentalStaffId, staff.Id)
                    .Set(c => c.UpdatedAt, DateTime.UtcNow));
        }
    }
}
