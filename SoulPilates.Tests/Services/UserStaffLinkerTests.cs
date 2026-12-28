using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Configuration;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P3-S09 — UserStaffLinker startup migration tests.
///
/// Two cases pin the contract:
///  1. Happy path: unique email match → link applied.
///  2. Ambiguous: two staff rows share the email → left unlinked.
/// </summary>
[Collection("Mongo")]
public class UserStaffLinkerTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private UserStaffLinker _linker = null!;

    public UserStaffLinkerTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"linker_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        // Minimal IServiceProvider — only the IHostedService.StartAsync
        // path uses it; the test drives LinkUnresolvedAsync directly.
        var sp = new ServiceCollection().BuildServiceProvider();
        _linker = new UserStaffLinker(sp, NullLogger<UserStaffLinker>.Instance);
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<string> SeedUserAsync(string email, string role = "Instructor", string? staffId = null)
    {
        var users = _ctx.GetCollection<User>("Users");
        var user = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Test User",
            Email = email,
            PasswordHash = "hash",
            Role = role,
            StaffId = staffId,
        };
        await users.InsertOneAsync(user);
        return user.Id!;
    }

    private async Task<string> SeedStaffAsync(string email)
    {
        var staff = _ctx.GetCollection<Staff>("Staff");
        var doc = new Staff
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Test Staff",
            Role = "INSTRUCTOR",
            Email = email,
        };
        await staff.InsertOneAsync(doc);
        return doc.Id!;
    }

    [Fact]
    public async Task Email_match_links_unique_instructor_user_to_staff()
    {
        // Happy path: one instructor user, exactly one staff row with
        // matching email → the user's StaffId is set, return count
        // reflects one link applied.
        var staffId = await SeedStaffAsync("anna@soulpilates.com");
        var userId = await SeedUserAsync("anna@soulpilates.com");

        var linked = await _linker.LinkUnresolvedAsync(_ctx.Database, new StaffDirectory(_ctx.Database), CancellationToken.None);

        linked.Should().Be(1);

        var users = _ctx.GetCollection<User>("Users");
        var reloaded = await users.Find(u => u.Id == userId).FirstAsync();
        reloaded.StaffId.Should().Be(staffId);
    }

    [Fact]
    public async Task Email_match_skips_user_when_multiple_staff_match()
    {
        // Ambiguous case: two staff rows share the same email — this
        // shouldn't happen in practice but defensive coding says the
        // linker must leave the user unlinked rather than guess.
        // The studio owner can resolve manually via the P3-S09b
        // admin UX (forthcoming).
        await SeedStaffAsync("ambiguous@soulpilates.com");
        await SeedStaffAsync("ambiguous@soulpilates.com");
        var userId = await SeedUserAsync("ambiguous@soulpilates.com");

        var linked = await _linker.LinkUnresolvedAsync(_ctx.Database, new StaffDirectory(_ctx.Database), CancellationToken.None);

        linked.Should().Be(0);

        var users = _ctx.GetCollection<User>("Users");
        var reloaded = await users.Find(u => u.Id == userId).FirstAsync();
        reloaded.StaffId.Should().BeNull();
    }
}
