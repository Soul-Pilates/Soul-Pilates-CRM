using FluentAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using SoulPilates.Core.Configuration;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Services;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P3-S06b — `IAnalyticsService.GetOccupancyAsync`. Asserts the contract
/// the `/admin/analytics` "Capacity utilisation" card consumes:
/// GROUP-only scope, COMPLETED-session-only denominator, dual rate
/// surface (CapacityRate + BookingFillRate), CANCELLED-session
/// exclusion, descending-by-CapacityRate ordering.
/// </summary>
[Collection("Mongo")]
public class OccupancyTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private AnalyticsService _analytics = null!;

    private static readonly DateTime WindowStart = new(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime WindowEnd = new(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);

    public OccupancyTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"occupancy_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _analytics = new AnalyticsService(_ctx);
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── Seed helpers ────────────────────────────────────────────────────

    private async Task<string> SeedSessionAsync(
        DateTime startUtc,
        string status = "COMPLETED",
        string format = "GROUP",
        int capacity = 10,
        string? blueprintId = null,
        string className = "Pilates Mat")
    {
        var sessions = _ctx.GetCollection<CalendarSession>("CalendarSessions");
        var session = new CalendarSession
        {
            Id = ObjectId.GenerateNewId().ToString(),
            StartTime = startUtc,
            EndTime = startUtc.AddHours(1),
            Status = status,
            Format = format,
            Capacity = capacity,
            InstructorId = ObjectId.GenerateNewId().ToString(),
            InstructorName = "Anna",
            ClassBlueprintId = blueprintId ?? ObjectId.GenerateNewId().ToString(),
            ClassName = className,
        };
        await sessions.InsertOneAsync(session);
        return session.Id!;
    }

    private Task SeedAttendanceAsync(string sessionId, string status)
    {
        var attendances = _ctx.GetCollection<Attendance>("Attendances");
        return attendances.InsertOneAsync(new Attendance
        {
            Id = ObjectId.GenerateNewId().ToString(),
            CalendarSessionId = sessionId,
            ClientId = ObjectId.GenerateNewId().ToString(),
            Status = status,
        });
    }

    private static AnalyticsRangeQuery DefaultRange() => new()
    {
        StartDate = WindowStart,
        EndDate = WindowEnd,
    };

    // ── Tests ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Empty_window_returns_empty_list()
    {
        // Contract: no completed group sessions in window → empty list
        // (NOT a single zero-row that the operator would mistake for
        // "we held a session and nobody showed").
        var rows = await _analytics.GetOccupancyAsync(DefaultRange());

        rows.Should().BeEmpty();
    }

    [Fact]
    public async Task Mixed_format_sessions_only_surface_group_rows_with_dual_rates()
    {
        // GROUP session: capacity 10, 4 CHECKED_IN + 2 BOOKED (no-show in flight)
        //   CapacityRate = 4/10 = 0.4
        //   BookingFillRate = 4/(4+2) = 0.6667
        var groupBp = ObjectId.GenerateNewId().ToString();
        var groupSession = await SeedSessionAsync(
            WindowStart.AddDays(5),
            blueprintId: groupBp,
            className: "Pilates Mat",
            format: "GROUP",
            capacity: 10);
        for (var i = 0; i < 4; i++) await SeedAttendanceAsync(groupSession, "CHECKED_IN");
        await SeedAttendanceAsync(groupSession, "BOOKED");
        await SeedAttendanceAsync(groupSession, "BOOKED");

        // PRIVATE session — should NOT appear in the result regardless of
        // attendance state. Section §15.2 says "Avg Group Class Occupancy"
        // and 1-on-1 occupancy is degenerate.
        var privateSession = await SeedSessionAsync(
            WindowStart.AddDays(6),
            blueprintId: ObjectId.GenerateNewId().ToString(),
            className: "Private Reformer",
            format: "PRIVATE",
            capacity: 1);
        await SeedAttendanceAsync(privateSession, "CHECKED_IN");

        var rows = await _analytics.GetOccupancyAsync(DefaultRange());

        rows.Should().HaveCount(1);
        rows[0].BlueprintId.Should().Be(groupBp);
        rows[0].BlueprintName.Should().Be("Pilates Mat");
        rows[0].SessionsHeld.Should().Be(1);
        rows[0].TotalCapacity.Should().Be(10);
        rows[0].CheckedInCount.Should().Be(4);
        rows[0].BookedCount.Should().Be(6);                                  // 4 CHECKED_IN + 2 BOOKED
        rows[0].CapacityRate.Should().Be(0.4000m);
        rows[0].BookingFillRate.Should().Be(Math.Round(4m / 6m, 4));         // 0.6667
    }

    [Fact]
    public async Task Cancelled_sessions_are_excluded_from_denominator()
    {
        // Studio held one COMPLETED group session at full house...
        var bp = ObjectId.GenerateNewId().ToString();
        var goodSession = await SeedSessionAsync(
            WindowStart.AddDays(5),
            status: "COMPLETED",
            blueprintId: bp,
            className: "Pilates Mat",
            capacity: 10);
        for (var i = 0; i < 8; i++) await SeedAttendanceAsync(goodSession, "CHECKED_IN");

        // ...and CANCELLED a second session. Its capacity (12) MUST NOT
        // dilute the studio's occupancy rate — operator decisions don't
        // penalise the metric. Without the exclusion the denominator
        // would be 22 and the rate would drop to 8/22 ≈ 36.4% (false
        // negative).
        var cancelledSession = await SeedSessionAsync(
            WindowStart.AddDays(6),
            status: "CANCELLED",
            blueprintId: bp,
            className: "Pilates Mat",
            capacity: 12);
        await SeedAttendanceAsync(cancelledSession, "BOOKED");

        var rows = await _analytics.GetOccupancyAsync(DefaultRange());

        rows.Should().HaveCount(1);
        rows[0].SessionsHeld.Should().Be(1);
        rows[0].TotalCapacity.Should().Be(10);                               // NOT 22
        rows[0].CapacityRate.Should().Be(0.8000m);                           // 8/10, not 8/22
        rows[0].BookedCount.Should().Be(8);                                  // cancelled-session BOOKED ignored
    }
}
