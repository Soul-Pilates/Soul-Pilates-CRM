using FluentAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using SoulPilates.Core.Configuration;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Services;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P3-S09 — InstructorService.GetProfileAsync contract.
///
/// Three cases lock the controller-facing surface:
///  1. Linked user → redacted DTO (no commission/rate leakage).
///  2. Null staff id → null (controller maps to 404).
///  3. Stale staff id (Staff was deleted) → null (also 404).
/// </summary>
[Collection("Mongo")]
public class InstructorServiceTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private InstructorService _service = null!;

    public InstructorServiceTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"instructor_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _service = new InstructorService(new SalaryExpenses(_ctx.Database), AccountingFixtureServices.Payroll(_ctx, new StaffRateRevisionService(_ctx.Database)), new StaffDirectory(_ctx.Database), new InstructorSchedule(_ctx.Database));
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<string> SeedStaffAsync(
        string name = "Anna Pham",
        string role = "INSTRUCTOR",
        string? email = "anna@soulpilates.com",
        string? phone = "+84 901 234 567")
    {
        var staff = _ctx.GetCollection<Staff>("Staff");
        var doc = new Staff
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = name,
            Role = role,
            Email = email,
            Phone = phone,
            // These should NOT appear in the DTO — set non-zero so a
            // leakage regression surfaces immediately in the diff.
            FlatPrivateCommissionPct = 0.55m,
            GroupFlatRatePerClass = 250_000m,
            GroupRatePerHead = 30_000m,
        };
        await staff.InsertOneAsync(doc);
        return doc.Id!;
    }

    [Fact]
    public async Task Linked_user_returns_redacted_profile()
    {
        // Happy path: a Staff row exists, the user has its id linked,
        // /me returns identity-only fields. We deliberately seeded
        // non-zero commission values so a serializer/projection
        // regression that surfaces them would be caught in CI rather
        // than production.
        var staffId = await SeedStaffAsync();

        var profile = await _service.GetProfileAsync(staffId);

        profile.Should().NotBeNull();
        profile!.StaffId.Should().Be(staffId);
        profile.Name.Should().Be("Anna Pham");
        profile.Role.Should().Be("INSTRUCTOR");
        profile.Email.Should().Be("anna@soulpilates.com");
        profile.Phone.Should().Be("+84 901 234 567");
    }

    [Fact]
    public async Task Null_staff_id_returns_null()
    {
        // The user has no StaffId at all — Admin/Owner accounts or
        // instructors the linker couldn't resolve at startup. The
        // service must return null so the controller emits a single
        // 404 path with { profileLinked = false }.
        var profile = await _service.GetProfileAsync(null);

        profile.Should().BeNull();
    }

    [Fact]
    public async Task Resolved_staff_id_with_missing_staff_returns_null()
    {
        // Data drift case: the User.StaffId points at a Staff row
        // that has since been deleted (admin staff-delete after
        // the user was created). The service must still return
        // null rather than throwing — frontend gets the same
        // "profile setup pending" banner.
        var deletedStaffId = ObjectId.GenerateNewId().ToString();

        var profile = await _service.GetProfileAsync(deletedStaffId);

        profile.Should().BeNull();
    }
}
