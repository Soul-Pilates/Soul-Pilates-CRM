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
/// P3-S04 — `IAnalyticsService.GetCustomerSegmentationAsync`. Asserts the
/// contract that the `/admin/analytics` "Customer mix" card consumes:
/// trailing-90d cohort window, ≥2 / =1 / 0 attendance bucketing, dormant
/// cross-check via active Client documents, in-window PAID-revenue join,
/// and the Q3-S04-2=(A) revenue-share math (denominator excludes DORMANT).
///
/// <para>
/// Range: 2026-04-01 inclusive → 2026-05-01 exclusive (April 2026). Cohort
/// window therefore is 2026-02-01 → 2026-05-01. All seeded attendances
/// anchor explicitly inside or outside that 90-day window so the bucket
/// boundary semantics are unambiguous in each case.
/// </para>
/// </summary>
[Collection("Mongo")]
public class CustomerSegmentationTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private AnalyticsService _analytics = null!;
    private IMongoCollection<Attendance> _attendances = null!;
    private IMongoCollection<Invoice> _invoices = null!;
    private IMongoCollection<Client> _clients = null!;

    private static readonly AnalyticsRangeQuery AprilWindow = new()
    {
        StartDate = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
        EndDate = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc),
    };

    public CustomerSegmentationTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"customer_seg_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _analytics = new AnalyticsService(_ctx);

        _attendances = _ctx.GetCollection<Attendance>("Attendances");
        _invoices = _ctx.GetCollection<Invoice>("Invoices");
        _clients = _ctx.GetCollection<Client>("Clients");
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── Helpers ──────────────────────────────────────────────────────────

    private static string NewId() => ObjectId.GenerateNewId().ToString();

    private async Task<string> SeedClientAsync(string fullName)
    {
        var id = NewId();
        await _clients.InsertOneAsync(new Client { Id = id, FullName = fullName });
        return id;
    }

    private Task SeedAttendanceAsync(string clientId, DateTime bookedAt, string status = "BOOKED")
        => _attendances.InsertOneAsync(new Attendance
        {
            ClientId = clientId,
            Status = status,
            BookedAt = bookedAt,
        });

    private Task SeedInvoiceAsync(string clientId, DateTime issueDate, decimal totalNet, string status = "PAID")
        => _invoices.InsertOneAsync(new Invoice
        {
            InvoiceNumber = $"INV-{Guid.NewGuid():N}",
            ClientId = clientId,
            IssueDate = issueDate,
            TotalGross = totalNet,
            TotalNet = totalNet,
            Status = status,
        });

    // ── Tests ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Empty_db_returns_three_zero_rows_in_fixed_order()
    {
        var rows = await _analytics.GetCustomerSegmentationAsync(AprilWindow);

        rows.Should().HaveCount(3);
        rows[0].Segment.Should().Be("RECURRING");
        rows[1].Segment.Should().Be("ONE_TIME");
        rows[2].Segment.Should().Be("DORMANT");
        rows.Should().OnlyContain(r => r.ClientCount == 0);
        rows.Should().OnlyContain(r => r.RevenueVnd == 0m);
        rows.Should().OnlyContain(r => r.RevenueShare == 0m);
    }

    [Fact]
    public async Task Threshold_boundary_at_one_vs_two_attendances_buckets_correctly()
    {
        // Cohort window: 2026-02-01 → 2026-05-01 (90d back from EndDate).
        var alice = await SeedClientAsync("Alice");   // 1 attendance → ONE_TIME
        var bob = await SeedClientAsync("Bob");       // 2 attendances → RECURRING (boundary)
        var carol = await SeedClientAsync("Carol");   // 5 attendances → RECURRING

        await SeedAttendanceAsync(alice, new DateTime(2026, 4, 10, 9, 0, 0, DateTimeKind.Utc));

        await SeedAttendanceAsync(bob, new DateTime(2026, 3, 15, 9, 0, 0, DateTimeKind.Utc));
        await SeedAttendanceAsync(bob, new DateTime(2026, 4, 20, 9, 0, 0, DateTimeKind.Utc));

        for (var i = 0; i < 5; i++)
        {
            await SeedAttendanceAsync(carol, new DateTime(2026, 4, 1, 9, 0, 0, DateTimeKind.Utc).AddDays(i * 3));
        }

        var rows = await _analytics.GetCustomerSegmentationAsync(AprilWindow);

        var recurring = rows.Single(r => r.Segment == "RECURRING");
        var oneTime = rows.Single(r => r.Segment == "ONE_TIME");
        recurring.ClientCount.Should().Be(2); // Bob + Carol
        recurring.AttendanceCount.Should().Be(7); // 2 + 5
        oneTime.ClientCount.Should().Be(1); // Alice
        oneTime.AttendanceCount.Should().Be(1);
    }

    [Fact]
    public async Task Status_filter_excludes_cancelled_and_no_show_attendances()
    {
        // A client with 1 BOOKED + 1 CHECKED_IN should be RECURRING.
        // A client with 1 BOOKED + several CANCELLED rows should be ONE_TIME.
        var alice = await SeedClientAsync("Alice");
        var bob = await SeedClientAsync("Bob");

        await SeedAttendanceAsync(alice, new DateTime(2026, 3, 10, 9, 0, 0, DateTimeKind.Utc), "BOOKED");
        await SeedAttendanceAsync(alice, new DateTime(2026, 4, 15, 9, 0, 0, DateTimeKind.Utc), "CHECKED_IN");

        await SeedAttendanceAsync(bob, new DateTime(2026, 3, 10, 9, 0, 0, DateTimeKind.Utc), "BOOKED");
        await SeedAttendanceAsync(bob, new DateTime(2026, 3, 20, 9, 0, 0, DateTimeKind.Utc), "CANCELLED");
        await SeedAttendanceAsync(bob, new DateTime(2026, 4, 5, 9, 0, 0, DateTimeKind.Utc), "NO_SHOW");
        await SeedAttendanceAsync(bob, new DateTime(2026, 4, 18, 9, 0, 0, DateTimeKind.Utc), "LATE_CANCEL");

        var rows = await _analytics.GetCustomerSegmentationAsync(AprilWindow);

        rows.Single(r => r.Segment == "RECURRING").ClientCount.Should().Be(1); // Alice
        rows.Single(r => r.Segment == "ONE_TIME").ClientCount.Should().Be(1);  // Bob — only the BOOKED counts
    }

    [Fact]
    public async Task Dormant_includes_clients_with_only_pre_window_attendances()
    {
        var dormant = await SeedClientAsync("Dormant");
        var oneTime = await SeedClientAsync("OneTime");

        // Dormant: a single attendance 200 days before the window end → outside cohort.
        // (200d > 90d, so this attendance does not put Dormant in the cohort.)
        await SeedAttendanceAsync(dormant, AprilWindow.EndDate.AddDays(-200));

        // OneTime: in-cohort attendance.
        await SeedAttendanceAsync(oneTime, new DateTime(2026, 4, 5, 9, 0, 0, DateTimeKind.Utc));

        var rows = await _analytics.GetCustomerSegmentationAsync(AprilWindow);

        rows.Single(r => r.Segment == "RECURRING").ClientCount.Should().Be(0);
        rows.Single(r => r.Segment == "ONE_TIME").ClientCount.Should().Be(1);
        rows.Single(r => r.Segment == "DORMANT").ClientCount.Should().Be(1); // Dormant
    }

    [Fact]
    public async Task Revenue_join_and_share_math_normalises_to_visible_binary_cohort()
    {
        // Setup: Alice = recurring (3 attendances), Bob = one-time, Carol = dormant
        // (last attendance 200 days before the window).
        // Revenue in window: Alice = 80M, Bob = 20M, Carol = 5M (legacy invoice).
        // RECURRING+ONE_TIME revenue = 100M. Q3-S04-2=(A): shares are 80% and 20%.
        // Dormant share is 0 (excluded from denominator) regardless of its 5M revenue.
        var alice = await SeedClientAsync("Alice");
        var bob = await SeedClientAsync("Bob");
        var carol = await SeedClientAsync("Carol");

        for (var i = 0; i < 3; i++)
        {
            await SeedAttendanceAsync(alice, new DateTime(2026, 4, 5, 9, 0, 0, DateTimeKind.Utc).AddDays(i * 5));
        }
        await SeedAttendanceAsync(bob, new DateTime(2026, 3, 25, 9, 0, 0, DateTimeKind.Utc));
        // Carol's only-ever attendance is well before the cohort window.
        await SeedAttendanceAsync(carol, AprilWindow.EndDate.AddDays(-200));

        await SeedInvoiceAsync(alice, new DateTime(2026, 4, 12, 12, 0, 0, DateTimeKind.Utc), 80_000_000m);
        await SeedInvoiceAsync(bob, new DateTime(2026, 4, 18, 12, 0, 0, DateTimeKind.Utc), 20_000_000m);
        await SeedInvoiceAsync(carol, new DateTime(2026, 4, 22, 12, 0, 0, DateTimeKind.Utc), 5_000_000m);

        // Out-of-window invoice for Alice — must NOT be counted.
        await SeedInvoiceAsync(alice, new DateTime(2026, 3, 10, 12, 0, 0, DateTimeKind.Utc), 9_999_999_999m);
        // Unpaid invoice for Bob — must NOT be counted.
        await SeedInvoiceAsync(bob, new DateTime(2026, 4, 19, 12, 0, 0, DateTimeKind.Utc), 7_777_777m, status: "PARTIAL");

        var rows = await _analytics.GetCustomerSegmentationAsync(AprilWindow);

        var rec = rows.Single(r => r.Segment == "RECURRING");
        rec.ClientCount.Should().Be(1);
        rec.RevenueVnd.Should().Be(80_000_000m);
        rec.RevenueShare.Should().Be(0.8000m);

        var ot = rows.Single(r => r.Segment == "ONE_TIME");
        ot.ClientCount.Should().Be(1);
        ot.RevenueVnd.Should().Be(20_000_000m);
        ot.RevenueShare.Should().Be(0.2000m);

        var dorm = rows.Single(r => r.Segment == "DORMANT");
        dorm.ClientCount.Should().Be(1);
        dorm.RevenueVnd.Should().Be(5_000_000m);
        // Dormant is intentionally excluded from the denominator — share = 0.
        dorm.RevenueShare.Should().Be(0m);
    }
}
