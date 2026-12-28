using FluentAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Configuration;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Services;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P3-S09b — admin login-management endpoints.
///
/// Three cases pin the contract on <see cref="StaffService"/>:
///  1. Create-login happy path → new User minted with role=Instructor + linked StaffId.
///  2. Create-login refuses duplicate email (returns null, no User created).
///  3. Link-existing applies StaffId in-place on an orphan user;
///     refuses to "steal" a user already linked to another staff.
/// </summary>
[Collection("Mongo")]
public class StaffLoginManagementTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private StaffService _service = null!;

    public StaffLoginManagementTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"stafflogin_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _service = AccountingFixtureServices.Staff(_ctx, new StaffRateRevisionService(_ctx.Database));
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<string> SeedStaffAsync(string name = "Anna Pham", string email = "anna@soulpilates.com")
    {
        var doc = new Staff
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = name,
            Role = "INSTRUCTOR",
            Email = email,
            IsActive = true,
        };
        await _ctx.GetCollection<Staff>("Staff").InsertOneAsync(doc);
        return doc.Id!;
    }

    private async Task<string> SeedUserAsync(string email, string role = "Instructor", string? staffId = null)
    {
        var user = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Test User",
            Email = email,
            PasswordHash = "hash",
            Role = role,
            StaffId = staffId,
        };
        await _ctx.GetCollection<User>("Users").InsertOneAsync(user);
        return user.Id!;
    }

    [Fact]
    public async Task CreateLogin_creates_user_and_links_staff_id()
    {
        // Happy path: studio owner creates a brand-new login for an
        // existing Staff row. The new User must come out with the
        // correct role, hashed password, and linked StaffId in one
        // atomic-feeling operation.
        var staffId = await SeedStaffAsync();

        var result = await _service.CreateLoginAsync(staffId, new CreateStaffLoginRequest
        {
            Email = "Anna@SoulPilates.com",   // case-sensitive normalization check
            Password = "Welcome2024!",
        });

        result.Should().NotBeNull();
        result!.HasLogin.Should().BeTrue();
        result.Email.Should().Be("anna@soulpilates.com"); // normalised

        // Reload from Mongo to confirm persistence + integrity.
        var users = _ctx.GetCollection<User>("Users");
        var stored = await users.Find(u => u.Email == "anna@soulpilates.com").FirstAsync();
        stored.Role.Should().Be("Instructor");
        stored.StaffId.Should().Be(staffId);
        stored.PasswordHash.Should().NotBe("Welcome2024!"); // must be hashed
        PasswordHasher.Verify("Welcome2024!", stored.PasswordHash).Should().BeTrue();
    }

    [Fact]
    public async Task CreateLogin_rejects_duplicate_email()
    {
        // Defensive: an admin user with this email already exists
        // (could be the studio owner themselves, or a previously-
        // created instructor login). The service must refuse to mint
        // a duplicate — otherwise the AuthService would return
        // whichever row Mongo finds first, a non-deterministic and
        // dangerous behaviour.
        var staffId = await SeedStaffAsync();
        await SeedUserAsync("anna@soulpilates.com", role: "Admin");

        var result = await _service.CreateLoginAsync(staffId, new CreateStaffLoginRequest
        {
            Email = "anna@soulpilates.com",
            Password = "Welcome2024!",
        });

        result.Should().BeNull();

        // Confirm no second user was inserted.
        var users = _ctx.GetCollection<User>("Users");
        var count = await users.CountDocumentsAsync(u => u.Email == "anna@soulpilates.com");
        count.Should().Be(1);
    }

    [Fact]
    public async Task LinkExistingUser_applies_staff_id_in_place()
    {
        // Real-world case: the User was created separately (perhaps
        // before the email-match linker could resolve them), and the
        // owner needs to manually attach them via the form.
        var staffId = await SeedStaffAsync();
        var userId = await SeedUserAsync("orphan@soulpilates.com");

        var result = await _service.LinkExistingUserAsync(staffId, new LinkStaffLoginRequest
        {
            Email = "orphan@soulpilates.com",
        });

        result.Should().NotBeNull();
        result!.HasLogin.Should().BeTrue();

        var users = _ctx.GetCollection<User>("Users");
        var reloaded = await users.Find(u => u.Id == userId).FirstAsync();
        reloaded.StaffId.Should().Be(staffId);

        // Now the second part of the contract: refuse to "steal" a
        // user already linked to another Staff row.
        var anotherStaff = await SeedStaffAsync(name: "Bao", email: "bao@soulpilates.com");
        var stealAttempt = await _service.LinkExistingUserAsync(anotherStaff, new LinkStaffLoginRequest
        {
            Email = "orphan@soulpilates.com",
        });
        stealAttempt.Should().BeNull(); // user is already linked → must refuse
    }
}
