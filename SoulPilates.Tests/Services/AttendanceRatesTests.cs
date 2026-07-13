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
/// P3-S06a — `IAnalyticsService.GetAttendanceRatesAsync`. Asserts the
/// contract that the `/admin/analytics` "Attendance health" card consumes:
/// completed-session-only denominator, RESERVED-attendance exclusion,
/// CANCELLED-session exclusion, three groupBy variants (instructor /
/// blueprint / timeSlot), descending-by-no-show-rate ordering with
/// attendance-count tie-break, empty-window null-safety.
/// </summary>
[Collection("Mongo")]
public class AttendanceRatesTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private AnalyticsService _analytics = null!;

    // Anchor every test inside a fixed, completed window so date-math
    // bugs don't accidentally pass on the back of "today is special".
    private static readonly DateTime WindowStart = new(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime WindowEnd = new(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);

    public AttendanceRatesTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"attendance_rates_tests_{Guid.NewGuid():N}";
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
        string? instructorId = null,
        string instructorName = "Anna",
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
            // Both fields are [BsonRepresentation(ObjectId)] — must be 24-hex.
            InstructorId = instructorId ?? ObjectId.GenerateNewId().ToString(),
            InstructorName = instructorName,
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
        var rows = await _analytics.GetAttendanceRatesAsync(DefaultRange(), "instructor");

        // Contract: no completed sessions in window → empty list (not a
        // confusing single zero-row).
        rows.Should().BeEmpty();
    }

    [Fact]
    public async Task GroupBy_instructor_ranks_descending_by_no_show_rate()
    {
        // Anna: 1 session, 4 attendances (1 NO_SHOW, 1 LATE_CANCEL, 2 CHECKED_IN) → no-show 25%.
        var annaId = ObjectId.GenerateNewId().ToString();
        var annaSession = await SeedSessionAsync(WindowStart.AddDays(5),
            instructorId: annaId, instructorName: "Anna");
        await SeedAttendanceAsync(annaSession, "CHECKED_IN");
        await SeedAttendanceAsync(annaSession, "CHECKED_IN");
        await SeedAttendanceAsync(annaSession, "NO_SHOW");
        await SeedAttendanceAsync(annaSession, "LATE_CANCEL");

        // Bao: 1 session, 4 attendances (2 NO_SHOW, 2 CHECKED_IN) → no-show 50%.
        var baoId = ObjectId.GenerateNewId().ToString();
        var baoSession = await SeedSessionAsync(WindowStart.AddDays(6),
            instructorId: baoId, instructorName: "Bao");
        await SeedAttendanceAsync(baoSession, "CHECKED_IN");
        await SeedAttendanceAsync(baoSession, "CHECKED_IN");
        await SeedAttendanceAsync(baoSession, "NO_SHOW");
        await SeedAttendanceAsync(baoSession, "NO_SHOW");

        var rows = await _analytics.GetAttendanceRatesAsync(DefaultRange(), "instructor");

        rows.Should().HaveCount(2);
        rows[0].GroupLabel.Should().Be("Bao"); // higher no-show rate ranks first
        rows[0].GroupKey.Should().Be(baoId);
        rows[0].NoShowRate.Should().Be(0.5000m);
        rows[0].LateCancelRate.Should().Be(0m);
        rows[1].GroupLabel.Should().Be("Anna");
        rows[1].GroupKey.Should().Be(annaId);
        rows[1].NoShowRate.Should().Be(0.2500m);
        rows[1].LateCancelRate.Should().Be(0.2500m);
    }

    [Fact]
    public async Task GroupBy_blueprint_uses_denormalised_class_name()
    {
        var pilatesBp = ObjectId.GenerateNewId().ToString();
        var pilatesSession = await SeedSessionAsync(WindowStart.AddDays(5),
            blueprintId: pilatesBp, className: "Pilates Mat");
        await SeedAttendanceAsync(pilatesSession, "CHECKED_IN");
        await SeedAttendanceAsync(pilatesSession, "NO_SHOW");

        var barreBp = ObjectId.GenerateNewId().ToString();
        var barreSession = await SeedSessionAsync(WindowStart.AddDays(6),
            blueprintId: barreBp, className: "Barre Flow");
        await SeedAttendanceAsync(barreSession, "CHECKED_IN");

        var rows = await _analytics.GetAttendanceRatesAsync(DefaultRange(), "blueprint");

        rows.Should().HaveCount(2);
        // Pilates Mat has 50% no-show, Barre 0% — Pilates ranks first.
        rows[0].GroupLabel.Should().Be("Pilates Mat");
        rows[0].GroupKey.Should().Be(pilatesBp);
        rows[0].NoShowRate.Should().Be(0.5000m);
        rows[1].GroupLabel.Should().Be("Barre Flow");
        rows[1].GroupKey.Should().Be(barreBp);
        rows[1].NoShowRate.Should().Be(0m);
    }

    [Fact]
    public async Task GroupBy_timeSlot_buckets_by_utc_hour()
    {
        // 09:00 UTC session with 1 NO_SHOW out of 2.
        var morningSession = await SeedSessionAsync(
            new DateTime(2026, 4, 5, 9, 0, 0, DateTimeKind.Utc));
        await SeedAttendanceAsync(morningSession, "CHECKED_IN");
        await SeedAttendanceAsync(morningSession, "NO_SHOW");

        // 18:00 UTC session, fully attended.
        var eveningSession = await SeedSessionAsync(
            new DateTime(2026, 4, 6, 18, 0, 0, DateTimeKind.Utc));
        await SeedAttendanceAsync(eveningSession, "CHECKED_IN");
        await SeedAttendanceAsync(eveningSession, "CHECKED_IN");

        var rows = await _analytics.GetAttendanceRatesAsync(DefaultRange(), "timeSlot");

        // Only buckets with ≥1 completed session appear — no zero-padded
        // 24-row response.
        rows.Should().HaveCount(2);
        rows[0].GroupKey.Should().Be("09");
        rows[0].GroupLabel.Should().Be("09:00");
        rows[0].NoShowRate.Should().Be(0.5000m);
        rows[1].GroupKey.Should().Be("18");
        rows[1].NoShowRate.Should().Be(0m);
    }

    [Fact]
    public async Task Cancelled_sessions_are_excluded_from_denominator()
    {
        var annaId = ObjectId.GenerateNewId().ToString();
        // Anna ran one COMPLETED session perfectly...
        var goodSession = await SeedSessionAsync(WindowStart.AddDays(5),
            status: "COMPLETED", instructorId: annaId, instructorName: "Anna");
        await SeedAttendanceAsync(goodSession, "CHECKED_IN");
        await SeedAttendanceAsync(goodSession, "CHECKED_IN");

        // ...and one session was CANCELLED by the studio. Attendances against
        // it would have been NO_SHOWs if counted, but they MUST NOT be — the
        // operator's contract is "studio cancellations don't penalise the
        // instructor".
        var cancelledSession = await SeedSessionAsync(WindowStart.AddDays(6),
            status: "CANCELLED", instructorId: annaId, instructorName: "Anna");
        await SeedAttendanceAsync(cancelledSession, "NO_SHOW");
        await SeedAttendanceAsync(cancelledSession, "NO_SHOW");

        var rows = await _analytics.GetAttendanceRatesAsync(DefaultRange(), "instructor");

        rows.Should().HaveCount(1);
        rows[0].GroupLabel.Should().Be("Anna");
        rows[0].CompletedSessions.Should().Be(1);
        rows[0].AttendanceCount.Should().Be(2);
        rows[0].NoShowRate.Should().Be(0m);  // would be 50% if cancelled-session NO_SHOWs leaked in
    }

    [Fact]
    public async Task Reserved_attendances_are_excluded_from_denominator()
    {
        // Session with 2 BOOKED, 1 NO_SHOW, 2 RESERVED. Without the RESERVED
        // exclusion the no-show rate would dilute to 1/5 = 20%; with it,
        // the rate is the correct 1/3 ≈ 33.33%.
        var session = await SeedSessionAsync(WindowStart.AddDays(5));
        await SeedAttendanceAsync(session, "BOOKED");
        await SeedAttendanceAsync(session, "BOOKED");
        await SeedAttendanceAsync(session, "NO_SHOW");
        await SeedAttendanceAsync(session, "RESERVED");
        await SeedAttendanceAsync(session, "RESERVED");

        var rows = await _analytics.GetAttendanceRatesAsync(DefaultRange(), "instructor");

        rows.Should().HaveCount(1);
        rows[0].AttendanceCount.Should().Be(3);            // BOOKED + BOOKED + NO_SHOW
        rows[0].NoShowCount.Should().Be(1);
        rows[0].NoShowRate.Should().Be(Math.Round(1m / 3m, 4));
    }
}
