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
/// P4-S08 — `IAnalyticsService.GetCohortRetentionAsync`. Asserts the contract
/// that the `/admin/analytics` cohort retention heat-map consumes:
/// <list type="bullet">
///   <item>Always returns exactly <c>cohorts</c> rows in chronological order.</item>
///   <item>Cohort assignment uses first BOOKED/CHECKED_IN attendance.</item>
///   <item>Clients with no attendances fall back to <c>Client.CreatedAt</c>.</item>
///   <item>Future cells use the <c>-1</c> sentinel.</item>
///   <item>Anonymous and RESERVED attendances are excluded.</item>
///   <item>RetentionPct rounds to 1dp AwayFromZero.</item>
/// </list>
/// </summary>
[Collection("Mongo")]
public class CohortRetentionTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private AnalyticsService _analytics = null!;

    public CohortRetentionTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"cohort_retention_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _analytics = new AnalyticsService(_ctx.Database);
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── Helpers ────────────────────────────────────────────────────────

    private static DateTime StartOfMonthUtc(DateTime d)
        => new DateTime(d.Year, d.Month, 1, 0, 0, 0, DateTimeKind.Utc);

    private static DateTime MonthsAgo(int months)
        => StartOfMonthUtc(DateTime.UtcNow).AddMonths(-months);

    private async Task<Client> SeedClientAsync(string fullName, DateTime? createdAt = null)
    {
        var client = new Client
        {
            Id = ObjectId.GenerateNewId().ToString(),
            FullName = fullName,
            CreatedAt = createdAt ?? DateTime.UtcNow,
        };
        await _ctx.GetCollection<Client>("Clients").InsertOneAsync(client);
        return client;
    }

    private Task SeedAttendanceAsync(string clientId, DateTime bookedAt, string status = "BOOKED")
    {
        var attendance = new Attendance
        {
            Id = ObjectId.GenerateNewId().ToString(),
            ClientId = clientId,
            BookedAt = bookedAt,
            Status = status,
        };
        return _ctx.GetCollection<Attendance>("Attendances").InsertOneAsync(attendance);
    }

    // ── Tests ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Empty_db_returns_exactly_twelve_rows_all_zero()
    {
        var rows = await _analytics.GetCohortRetentionAsync(12);

        // Always 12 rows for the heatmap rectangle invariant.
        rows.Should().HaveCount(12);
        rows.All(r => r.CohortSize == 0).Should().BeTrue();
        // Every cell has 12 entries; future-sentinel cells use -1, others use 0.
        rows.All(r => r.Cells.Count == 12).Should().BeTrue();
    }

    [Fact]
    public async Task Single_client_with_one_attendance_makes_M0_one_hundred_percent()
    {
        var client = await SeedClientAsync("Asma");
        // Attendance in the current month → cohort = current month → M0 = 100%.
        await SeedAttendanceAsync(client.Id!, DateTime.UtcNow);

        var rows = await _analytics.GetCohortRetentionAsync(12);

        // Newest cohort is the LAST row.
        var currentCohort = rows.Last();
        currentCohort.CohortSize.Should().Be(1);
        currentCohort.Cells[0].ActiveClients.Should().Be(1);
        currentCohort.Cells[0].RetentionPct.Should().Be(100.0m);
    }

    [Fact]
    public async Task Cohort_size_uses_first_BOOKED_attendance_not_RESERVED()
    {
        var client = await SeedClientAsync("Yusuf");
        // RESERVED attendance 3 months ago — should NOT define the cohort.
        await SeedAttendanceAsync(client.Id!, MonthsAgo(3), "RESERVED");
        // BOOKED 2 months ago — this is the real first engagement → cohort = -2.
        await SeedAttendanceAsync(client.Id!, MonthsAgo(2), "BOOKED");

        var rows = await _analytics.GetCohortRetentionAsync(12);

        // RESERVED gets filtered out at the Mongo layer; the cohort row should
        // be 2 months ago, not 3.
        var twoMonthsAgoRow = rows[rows.Count - 1 - 2]; // 0=oldest..11=newest
        twoMonthsAgoRow.CohortSize.Should().Be(1);
        var threeMonthsAgoRow = rows[rows.Count - 1 - 3];
        threeMonthsAgoRow.CohortSize.Should().Be(0);
    }

    [Fact]
    public async Task Client_with_no_attendances_falls_back_to_CreatedAt_cohort()
    {
        // Created last month, no attendance ever → cohort = last month.
        await SeedClientAsync("Bilqis", createdAt: MonthsAgo(1));

        var rows = await _analytics.GetCohortRetentionAsync(12);

        var lastMonthRow = rows[rows.Count - 1 - 1];
        lastMonthRow.CohortSize.Should().Be(1);
        // M0 (last month itself) has zero active because client never booked.
        lastMonthRow.Cells[0].ActiveClients.Should().Be(0);
        lastMonthRow.Cells[0].RetentionPct.Should().Be(0m);
    }

    [Fact]
    public async Task Future_offset_cells_carry_minus_one_sentinel()
    {
        // Single client in current cohort → only M0 is observable; M1..M11 future.
        var client = await SeedClientAsync("Hafsa");
        await SeedAttendanceAsync(client.Id!, DateTime.UtcNow);

        var rows = await _analytics.GetCohortRetentionAsync(12);

        var currentCohort = rows.Last();
        currentCohort.Cells[0].RetentionPct.Should().Be(100.0m);
        for (var i = 1; i < 12; i++)
        {
            currentCohort.Cells[i].RetentionPct.Should().Be(-1m,
                $"M{i} is in the future for the current cohort");
            currentCohort.Cells[i].ActiveClients.Should().Be(0);
        }
    }

    [Fact]
    public async Task Anonymous_clientId_attendances_are_excluded()
    {
        // Anonymous attendance (24-zero ObjectId sentinel) shouldn't form a cohort
        // nor contribute to any cell.
        await SeedAttendanceAsync("000000000000000000000000", DateTime.UtcNow);

        var rows = await _analytics.GetCohortRetentionAsync(12);

        rows.All(r => r.CohortSize == 0).Should().BeTrue();
    }

    [Fact]
    public async Task RetentionPct_rounds_to_one_decimal_AwayFromZero()
    {
        // Cohort of 3 clients booked 3 months ago. Two are active in M0, one
        // is active in M1. → M0 = 2/3 = 66.6666... → 66.7%.
        var c1 = await SeedClientAsync("A");
        var c2 = await SeedClientAsync("B");
        var c3 = await SeedClientAsync("C");
        var threeMonthsAgo = MonthsAgo(3);
        // All three book in their cohort month (M0).
        await SeedAttendanceAsync(c1.Id!, threeMonthsAgo);
        await SeedAttendanceAsync(c2.Id!, threeMonthsAgo);
        await SeedAttendanceAsync(c3.Id!, threeMonthsAgo);
        // Only first two come back in M1 (= two months ago).
        await SeedAttendanceAsync(c1.Id!, MonthsAgo(2));
        await SeedAttendanceAsync(c2.Id!, MonthsAgo(2));

        var rows = await _analytics.GetCohortRetentionAsync(12);

        var threeMonthsAgoRow = rows[rows.Count - 1 - 3];
        threeMonthsAgoRow.CohortSize.Should().Be(3);
        threeMonthsAgoRow.Cells[0].RetentionPct.Should().Be(100.0m);
        threeMonthsAgoRow.Cells[1].RetentionPct.Should().Be(66.7m); // rounded AwayFromZero
    }

    [Fact]
    public async Task Cohorts_clamp_to_range_1_to_24()
    {
        // cohorts=0 is clamped to 1; cohorts=99 is clamped to 24.
        (await _analytics.GetCohortRetentionAsync(0)).Should().HaveCount(1);
        (await _analytics.GetCohortRetentionAsync(99)).Should().HaveCount(24);
    }

    [Fact]
    public async Task Same_client_booking_multiple_times_in_same_month_counts_once_per_cell()
    {
        // Distinct-active-clients invariant: even with 5 attendances in one
        // month, the cell shows 1 client, not 5.
        var client = await SeedClientAsync("Maryam");
        for (var i = 0; i < 5; i++)
        {
            await SeedAttendanceAsync(client.Id!, DateTime.UtcNow.AddDays(-i));
        }

        var rows = await _analytics.GetCohortRetentionAsync(12);

        var currentCohort = rows.Last();
        currentCohort.CohortSize.Should().Be(1);
        currentCohort.Cells[0].ActiveClients.Should().Be(1);
        currentCohort.Cells[0].RetentionPct.Should().Be(100.0m);
    }
}
