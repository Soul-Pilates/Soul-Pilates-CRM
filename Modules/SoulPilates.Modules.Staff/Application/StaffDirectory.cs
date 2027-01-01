using MongoDB.Driver;
using SoulPilates.Modules.Staff.Contracts;

namespace SoulPilates.Modules.Staff.Application;

using Staff = SoulPilates.Modules.Staff.Contracts.Staff;

internal sealed class StaffDirectory(IMongoDatabase db) : IStaffDirectory, IRentalStaffQuery
{
    private readonly IMongoCollection<Staff> _staff = db.GetCollection<Staff>("Staff");

    public async Task<InstructorProfileDto?> GetProfileAsync(string? staffId)
    {
        // Two null-cases collapse to a single 404 in the controller:
        // 1. The user has no StaffId at all (the startup linker
        //    couldn't resolve them, or they're Admin/Owner).
        // 2. The user has a StaffId but the referenced Staff row was
        //    deleted (data drift between the User and Staff
        //    collections, possible after an admin staff-delete).
        if (string.IsNullOrWhiteSpace(staffId)) return null;

        var staff = await GetAsync(staffId);
        if (staff == null) return null;

        // Explicit field-by-field projection — locks the redaction
        // surface so a future Staff schema expansion (e.g. a new
        // financial field) can't accidentally leak via reflection
        // or a serializer behaviour change.
        return new InstructorProfileDto
        {
            StaffId = staff.Id!,
            Name = staff.Name,
            Role = staff.Role,
            Email = staff.Email,
            Phone = staff.Phone,
        };
    }

    public async Task<Staff?> GetAsync(string id) => await _staff.Find(s => s.Id == id).FirstOrDefaultAsync();

    public async Task<Staff?> FindByUserAsync(string? userId, string? email)
    {
        var filters = new List<FilterDefinition<Staff>>();
        if (!string.IsNullOrWhiteSpace(userId))
            filters.Add(Builders<Staff>.Filter.Eq(s => s.UserId, userId));
        if (!string.IsNullOrWhiteSpace(email))
            filters.Add(Builders<Staff>.Filter.Eq(s => s.Email, email));
        if (filters.Count == 0) return null;
        return await _staff.Find(Builders<Staff>.Filter.Or(filters)).FirstOrDefaultAsync();
    }

    // Two matches are enough to reject ambiguous links during startup.
    public Task<List<Staff>> FindLinkCandidatesAsync(string email, CancellationToken ct) =>
        _staff.Find(s => s.Email == email).Limit(2).ToListAsync(ct);

    public Task SetUserIdAsync(string staffId, string? userId) =>
        _staff.UpdateOneAsync(s => s.Id == staffId, Builders<Staff>.Update.Set(s => s.UserId, userId));

    public Task<List<RentalStaff>> FindInstructorsAsync(string? search)
    {
        var fb = Builders<Staff>.Filter;
        var filter = fb.And(
            fb.Eq(s => s.IsActive, true),
            fb.Eq(s => s.Role, "FREELANCE"));

        if (!string.IsNullOrWhiteSpace(search))
        {
            var rx = new MongoDB.Bson.BsonRegularExpression(search.Trim(), "i");
            filter &= fb.Or(
                fb.Regex(s => s.Name, rx),
                fb.Regex(s => s.Email, rx),
                fb.Regex(s => s.Phone, rx));
        }

        return _staff.Find(filter).SortBy(s => s.Name)
            .Project(s => new RentalStaff(s.Id!, s.StudioRentalClientId, s.Name, s.Email, s.Phone, s.CreatedAt))
            .ToListAsync();
    }

    public async Task<Dictionary<string, string?>> GetLinkedClientsAsync(List<string> staffIds) =>
        (await _staff.Find(s => staffIds.Contains(s.Id!)).Project(s => new { s.Id, s.StudioRentalClientId })
            .ToListAsync()).ToDictionary(s => s.Id!, s => s.StudioRentalClientId);

    public Task<List<Staff>> ListActiveInstructorsAsync() =>
        _staff.Find(s => s.IsActive && (s.Role == "INSTRUCTOR" || s.Role == "HEADINSTRUCTOR"))
            .SortBy(s => s.Name).ToListAsync();
}
