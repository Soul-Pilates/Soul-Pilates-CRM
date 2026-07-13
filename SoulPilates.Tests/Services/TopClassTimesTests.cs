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
/// P3-S03 — `IAnalyticsService.GetTopClassTimesAsync`. Asserts the contract
/// that the `/admin/analytics` Top Class Times bar chart consumes:
/// hour-of-day bucketing, BOOKED/CHECKED_IN-only counting, format-filter
/// behaviour, and the AttendedCount / (SessionsHeld * AvgCapacity)
/// occupancy math.
///
/// <para>
/// Range: 2026-04-01 inclusive → 2026-05-01 exclusive. All seeded sessions
/// anchor to mid-window so we don't accidentally test boundary semantics here
/// (those are covered by the dedicated boundary case below).
/// </para>
/// </summary>
[Collection("Mongo")]
public class TopClassTimesTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private AnalyticsService _analytics = null!;
    private IMongoCollection<CalendarSession> _sessions = null!;
    private IMongoCollection<Attendance> _attendances = null!;

    private static readonly AnalyticsRangeQuery AprilWindow = new()
    {
        StartDate = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
        EndDate = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc),
    };

    public TopClassTimesTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"top_class_times_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _analytics = new AnalyticsService(_ctx);

        _sessions = _ctx.GetCollection<CalendarSession>("CalendarSessions");
        _attendances = _ctx.GetCollection<Attendance>("Attendances");
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── Helpers ──────────────────────────────────────────────────────────

    private static string NewId() => ObjectId.GenerateNewId().ToString();

    private async Task<string> SeedSessionAsync(
        DateTime startTime,
        string format = "GROUP",
        string status = "SCHEDULED",
        int capacity = 10)
    {
        var id = NewId();
        await _sessions.InsertOneAsync(new CalendarSession
        {
            Id = id,
            ClassBlueprintId = NewId(),
            InstructorId = NewId(),
            StartTime = startTime,
            EndTime = startTime.AddHours(1),
            Capacity = capacity,
            Status = status,
            Format = format,
        });
        return id;
    }

    private Task SeedAttendanceAsync(string sessionId, string status = "BOOKED")
        => _attendances.InsertOneAsync(new Attendance
        {
            CalendarSessionId = sessionId,
            ClientId = NewId(),
            Status = status,
            BookedAt = DateTime.UtcNow,
        });

    // ── Tests ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Empty_db_returns_empty_list()
    {
        var rows = await _analytics.GetTopClassTimesAsync(AprilWindow);
        rows.Should().BeEmpty();
    }

    [Fact]
    public async Task Booking_count_includes_only_booked_and_checked_in()
    {
        var session = await SeedSessionAsync(new DateTime(2026, 4, 10, 9, 0, 0, DateTimeKind.Utc));

        await SeedAttendanceAsync(session, "BOOKED");
        await SeedAttendanceAsync(session, "BOOKED");
        await SeedAttendanceAsync(session, "CHECKED_IN");
        await SeedAttendanceAsync(session, "CANCELLED"); // excluded
        await SeedAttendanceAsync(session, "NO_SHOW");   // excluded
        await SeedAttendanceAsync(session, "LATE_CANCEL"); // excluded

        var rows = await _analytics.GetTopClassTimesAsync(AprilWindow);

        rows.Should().ContainSingle();
        rows[0].HourOfDay.Should().Be(9);
        rows[0].BookingCount.Should().Be(3); // 2 BOOKED + 1 CHECKED_IN
        rows[0].AttendedCount.Should().Be(1); // only CHECKED_IN
    }

    [Fact]
    public async Task Hour_bucketing_is_correct_at_boundaries()
    {
        // Two distinct hour buckets: 09:00 and 09:59 should both land in the
        // 9-am bucket; 10:00 should be its own bucket.
        var nine_00 = await SeedSessionAsync(new DateTime(2026, 4, 10, 9, 0, 0, DateTimeKind.Utc));
        var nine_59 = await SeedSessionAsync(new DateTime(2026, 4, 11, 9, 59, 0, DateTimeKind.Utc));
        var ten_00 = await SeedSessionAsync(new DateTime(2026, 4, 12, 10, 0, 0, DateTimeKind.Utc));

        // One booking in each session.
        await SeedAttendanceAsync(nine_00, "BOOKED");
        await SeedAttendanceAsync(nine_59, "BOOKED");
        await SeedAttendanceAsync(ten_00, "BOOKED");

        var rows = await _analytics.GetTopClassTimesAsync(AprilWindow);

        rows.Should().HaveCount(2);
        var nineBucket = rows.Single(r => r.HourOfDay == 9);
        nineBucket.SessionsHeld.Should().Be(2);  // 09:00 + 09:59
        nineBucket.BookingCount.Should().Be(2);
        var tenBucket = rows.Single(r => r.HourOfDay == 10);
        tenBucket.SessionsHeld.Should().Be(1);
    }

    [Fact]
    public async Task Format_filter_narrows_to_specified_format()
    {
        var groupSession = await SeedSessionAsync(
            new DateTime(2026, 4, 10, 9, 0, 0, DateTimeKind.Utc), format: "GROUP");
        var privateSession = await SeedSessionAsync(
            new DateTime(2026, 4, 11, 9, 0, 0, DateTimeKind.Utc), format: "PRIVATE");

        await SeedAttendanceAsync(groupSession, "BOOKED");
        await SeedAttendanceAsync(privateSession, "BOOKED");

        var groupOnly = await _analytics.GetTopClassTimesAsync(AprilWindow, format: "GROUP");

        groupOnly.Should().ContainSingle();
        groupOnly[0].Format.Should().Be("GROUP");
        groupOnly[0].BookingCount.Should().Be(1);

        // No filter → both formats show, as two separate bucket rows.
        var both = await _analytics.GetTopClassTimesAsync(AprilWindow, format: null);
        both.Should().HaveCount(2);
        both.Select(r => r.Format).Should().Contain(new[] { "GROUP", "PRIVATE" });
    }

    [Fact]
    public async Task Occupancy_pct_uses_attended_over_capacity_sum()
    {
        // Two SessionsHeld at 10am, capacity 10 each → CapacitySum=20.
        // 15 CHECKED_IN attendances total → 15/20 = 75%.
        // (Intentionally over-counts attendees because the test's job is to
        // assert the math, not realism — in production AttendedCount can never
        // exceed capacity, but the formula must still compute correctly.)
        var s1 = await SeedSessionAsync(new DateTime(2026, 4, 10, 10, 0, 0, DateTimeKind.Utc), capacity: 10);
        var s2 = await SeedSessionAsync(new DateTime(2026, 4, 11, 10, 0, 0, DateTimeKind.Utc), capacity: 10);

        for (var i = 0; i < 8; i++) await SeedAttendanceAsync(s1, "CHECKED_IN");
        for (var i = 0; i < 7; i++) await SeedAttendanceAsync(s2, "CHECKED_IN");

        var rows = await _analytics.GetTopClassTimesAsync(AprilWindow);

        rows.Should().ContainSingle();
        rows[0].AttendedCount.Should().Be(15);
        rows[0].SessionsHeld.Should().Be(2);
        rows[0].OccupancyPct.Should().Be(75.0m);
    }
}
