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
/// P3-S06b — `IAnalyticsService.GetBookingLeadTimeAsync`. Asserts the
/// contract the `/admin/analytics` "Booking lead time" histogram
/// consumes: five-bucket fixed order, missing-bucket-zero-fill,
/// CANCELLED-attendance exclusion (Q3-S06b-3 = B), bucket-boundary
/// classifier accuracy, share normalisation.
/// </summary>
[Collection("Mongo")]
public class BookingLeadTimeTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private AnalyticsService _analytics = null!;

    // Anchor a single session date so each lead-time test can compute
    // BookedAt offsets cleanly. WindowStart < SessionStart < WindowEnd.
    private static readonly DateTime WindowStart = new(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime WindowEnd = new(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime SessionStart = new(2026, 4, 20, 10, 0, 0, DateTimeKind.Utc);

    public BookingLeadTimeTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"booking_lead_time_tests_{Guid.NewGuid():N}";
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

    private async Task<string> SeedSessionAsync()
    {
        var sessions = _ctx.GetCollection<CalendarSession>("CalendarSessions");
        var session = new CalendarSession
        {
            Id = ObjectId.GenerateNewId().ToString(),
            StartTime = SessionStart,
            EndTime = SessionStart.AddHours(1),
            Status = "COMPLETED",
            Format = "GROUP",
            Capacity = 10,
            InstructorId = ObjectId.GenerateNewId().ToString(),
            InstructorName = "Anna",
            ClassBlueprintId = ObjectId.GenerateNewId().ToString(),
            ClassName = "Pilates Mat",
        };
        await sessions.InsertOneAsync(session);
        return session.Id!;
    }

    private Task SeedAttendanceAsync(string sessionId, DateTime bookedAtUtc, string status = "BOOKED")
    {
        var attendances = _ctx.GetCollection<Attendance>("Attendances");
        return attendances.InsertOneAsync(new Attendance
        {
            Id = ObjectId.GenerateNewId().ToString(),
            CalendarSessionId = sessionId,
            ClientId = ObjectId.GenerateNewId().ToString(),
            Status = status,
            BookedAt = bookedAtUtc,
        });
    }

    private static AnalyticsRangeQuery DefaultRange() => new()
    {
        StartDate = WindowStart,
        EndDate = WindowEnd,
    };

    // ── Tests ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Bucket_boundaries_classify_attendances_correctly()
    {
        // Seed one session, then five attendances each landing in a
        // distinct canonical bucket. The boundaries are tested as
        // *deliberately mid-bucket* (e.g. 0.5d for SAME_DAY, 1.5d for
        // 1_2_DAYS) so a future off-by-one tweak in `ClassifyDays` will
        // surface here rather than at the bucket edge.
        var sessionId = await SeedSessionAsync();

        // 12h before session → 0.5 days → SAME_DAY
        await SeedAttendanceAsync(sessionId, SessionStart.AddHours(-12));
        // 1.5 days before → 1_2_DAYS
        await SeedAttendanceAsync(sessionId, SessionStart.AddDays(-1.5));
        // 5 days before → 3_7_DAYS
        await SeedAttendanceAsync(sessionId, SessionStart.AddDays(-5));
        // 10 days before → 8_14_DAYS
        await SeedAttendanceAsync(sessionId, SessionStart.AddDays(-10));
        // 20 days before → 15_PLUS_DAYS
        await SeedAttendanceAsync(sessionId, SessionStart.AddDays(-20));

        var rows = await _analytics.GetBookingLeadTimeAsync(DefaultRange());

        // Always exactly five rows in canonical order.
        rows.Should().HaveCount(5);
        rows.Select(r => r.BucketKey).Should().ContainInOrder(
            BookingLeadTimeBuckets.OrderedKeys);

        // One per bucket, share is exactly 0.2 each.
        rows.Should().AllSatisfy(r => r.BookingCount.Should().Be(1));
        rows.Should().AllSatisfy(r => r.Share.Should().Be(0.2000m));

        // Labels come from the canonical helper (covers the en-dash etc).
        rows[0].BucketLabel.Should().Be("Same day");
        rows[1].BucketLabel.Should().Be("1–2 days");
        rows[2].BucketLabel.Should().Be("3–7 days");
        rows[3].BucketLabel.Should().Be("8–14 days");
        rows[4].BucketLabel.Should().Be("15+ days");
    }

    [Fact]
    public async Task Cancelled_attendances_are_excluded_from_histogram()
    {
        // Per Q3-S06b-3 = (B), the histogram measures actual attendances,
        // not booking intent. A booking made 10 days early then cancelled
        // is interesting data ("we have 10-day-ahead bookers!") but was
        // explicitly excluded by the operator default — the spreadsheet
        // rolls up real attendances.
        var sessionId = await SeedSessionAsync();

        await SeedAttendanceAsync(sessionId, SessionStart.AddDays(-5), status: "BOOKED");      // 3_7_DAYS
        await SeedAttendanceAsync(sessionId, SessionStart.AddDays(-5), status: "CHECKED_IN");  // 3_7_DAYS
        await SeedAttendanceAsync(sessionId, SessionStart.AddDays(-10), status: "CANCELLED");  // 8_14_DAYS — excluded
        await SeedAttendanceAsync(sessionId, SessionStart.AddDays(-2), status: "NO_SHOW");     // 1_2_DAYS — excluded
        await SeedAttendanceAsync(sessionId, SessionStart.AddHours(-6), status: "RESERVED");   // SAME_DAY — excluded

        var rows = await _analytics.GetBookingLeadTimeAsync(DefaultRange());

        rows.Should().HaveCount(5);

        // Only the two qualifying bookings (BOOKED + CHECKED_IN) land in
        // 3_7_DAYS. Every other bucket sits at zero — the chart still
        // renders five bars so the X-axis stays consistent.
        var threeToSeven = rows.Single(r => r.BucketKey == BookingLeadTimeBuckets.ThreeToSevenDays);
        threeToSeven.BookingCount.Should().Be(2);
        threeToSeven.Share.Should().Be(1.0000m);

        var others = rows.Where(r => r.BucketKey != BookingLeadTimeBuckets.ThreeToSevenDays);
        others.Should().AllSatisfy(r => r.BookingCount.Should().Be(0));
        others.Should().AllSatisfy(r => r.Share.Should().Be(0m));
    }
}
