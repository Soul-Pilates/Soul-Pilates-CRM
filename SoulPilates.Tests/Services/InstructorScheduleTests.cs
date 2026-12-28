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
/// P3-S10 — instructor self-service schedule endpoint.
///
/// Two contract-locking cases:
///  1. Schedule is scoped to the requesting instructor only —
///     another instructor's sessions must NEVER appear.
///  2. The roster projection redacts phone + email even when those
///     fields are populated on the underlying Attendance row.
/// </summary>
[Collection("Mongo")]
public class InstructorScheduleTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private InstructorService _service = null!;

    public InstructorScheduleTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"instructorsched_tests_{Guid.NewGuid():N}";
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

    private async Task<Staff> SeedStaffAsync(string name)
    {
        var staff = new Staff
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = name,
            Role = "INSTRUCTOR",
            IsActive = true,
        };
        await _ctx.GetCollection<Staff>("Staff").InsertOneAsync(staff);
        return staff;
    }

    private async Task<CalendarSession> SeedSessionAsync(string instructorId, DateTime startTime, string status = "SCHEDULED")
    {
        var session = new CalendarSession
        {
            Id = ObjectId.GenerateNewId().ToString(),
            InstructorId = instructorId,
            StartTime = startTime,
            EndTime = startTime.AddHours(1),
            Status = status,
            Capacity = 6,
            CurrentBookings = 0,
            ClassName = "Mat Flow",
            Format = "GROUP",
            ClassBlueprintId = ObjectId.GenerateNewId().ToString(),
        };
        await _ctx.GetCollection<CalendarSession>("CalendarSessions").InsertOneAsync(session);
        return session;
    }

    [Fact]
    public async Task GetUpcomingSchedule_returns_only_this_instructors_sessions()
    {
        // Defensive integration test: seed two instructors with one
        // upcoming session each, query for instructor A, and verify
        // instructor B's session doesn't leak. Catches accidental
        // dropped-filter regressions in InstructorService.
        var alice = await SeedStaffAsync("Alice");
        var bob = await SeedStaffAsync("Bob");
        var tomorrow = DateTime.UtcNow.AddDays(1);
        var aliceSession = await SeedSessionAsync(alice.Id!, tomorrow);
        var bobSession = await SeedSessionAsync(bob.Id!, tomorrow);

        var aliceSchedule = await _service.GetUpcomingScheduleAsync(alice.Id);

        aliceSchedule.Should().HaveCount(1);
        aliceSchedule[0].SessionId.Should().Be(aliceSession.Id);
        aliceSchedule.Should().NotContain(e => e.SessionId == bobSession.Id);
    }

    [Fact]
    public async Task GetUpcomingSchedule_roster_omits_client_phone_and_email()
    {
        // The redaction is a public-API guarantee — clients should
        // never see another client's contact details, and instructors
        // (despite being trusted) get prep info, not contact info, via
        // the portal. Pin the contract with a positive-leakage attempt:
        // populate phone+email on the seed, then assert the DTO's
        // public surface area doesn't expose them.
        var alice = await SeedStaffAsync("Alice");
        var tomorrow = DateTime.UtcNow.AddDays(1);
        var session = await SeedSessionAsync(alice.Id!, tomorrow);

        var attendance = new Attendance
        {
            Id = ObjectId.GenerateNewId().ToString(),
            CalendarSessionId = session.Id,
            ClientId = ObjectId.GenerateNewId().ToString(),
            Status = "BOOKED",
            ClientName = "Maria N.",
            ClientPhone = "+84 901 234 567",   // Must NOT appear in DTO
            ClientEmail = "maria@example.com",  // Must NOT appear in DTO
            Goals = "Recovering from a shoulder injury — set up the bolster.",
        };
        await _ctx.GetCollection<Attendance>("Attendances").InsertOneAsync(attendance);

        var schedule = await _service.GetUpcomingScheduleAsync(alice.Id);

        schedule.Should().HaveCount(1);
        var roster = schedule[0].Roster;
        roster.Should().HaveCount(1);
        roster[0].ClientName.Should().Be("Maria N.");
        roster[0].Goals.Should().Be("Recovering from a shoulder injury — set up the bolster.");

        // The DTO type itself doesn't expose phone or email. We assert
        // that via reflection — if a future "helpful" refactor adds
        // those fields back, this test fails loudly.
        var dtoType = roster[0].GetType();
        dtoType.GetProperty("ClientPhone").Should().BeNull("client phone must never appear in the instructor roster DTO");
        dtoType.GetProperty("ClientEmail").Should().BeNull("client email must never appear in the instructor roster DTO");
    }
}
