using MongoDB.Driver;
using SoulPilates.Modules.Identity.Contracts;

namespace SoulPilates.Modules.Identity.Application;

internal sealed class StaffLogins(IMongoDatabase db, IStaffDirectory directory) : IStaffLogins
{
    private readonly IStaffDirectory _staff = directory;
    private readonly IMongoCollection<User> _users = db.GetCollection<User>("Users");

    public async Task SyncUserAsync(string id, string? linkedUserId, string name, string role)
    {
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
                    .Set(u => u.Role, MapStaffRoleToUserRole(role))
                    .Set(u => u.Name, name));
        }
    }

    public async Task<StaffLoginDto> GetLoginStatusAsync(string staffId)
    {
        var staff = await _staff.GetAsync(staffId);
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
        var staff = await _staff.GetAsync(staffId);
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

        await _staff.SetUserIdAsync(staffId, newUser.Id);

        return new StaffLoginDto
        {
            HasLogin = true,
            UserId = newUser.Id,
            Email = newUser.Email,
        };
    }

    public async Task<StaffLoginDto?> LinkExistingUserAsync(string staffId, LinkStaffLoginRequest request)
    {
        var staff = await _staff.GetAsync(staffId);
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

        await _staff.SetUserIdAsync(staffId, user.Id);

        return new StaffLoginDto
        {
            HasLogin = true,
            UserId = user.Id,
            Email = user.Email,
        };
    }

    public async Task<bool> UnlinkLoginAsync(string staffId)
    {
        var staff = await _staff.GetAsync(staffId);
        var linkedUserId = staff?.UserId;
        var user = await _users
            .Find(u => u.StaffId == staffId || (!string.IsNullOrWhiteSpace(linkedUserId) && u.Id == linkedUserId))
            .FirstOrDefaultAsync();
        if (user is null) return false;

        var clearUserStaffId = Builders<User>.Update.Set(u => u.StaffId, (string?)null);
        await _users.UpdateOneAsync(
            Builders<User>.Filter.Eq(u => u.Id, user.Id),
            clearUserStaffId);

        await _staff.SetUserIdAsync(staffId, null);

        return true;
    }

    public async Task<StaffLoginDto?> ResetLoginPasswordAsync(string staffId, string newPassword)
    {
        var staff = await _staff.GetAsync(staffId);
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
}
