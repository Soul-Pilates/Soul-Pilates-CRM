using SoulPilates.Persistence.MongoDB;
using FluentAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P3-S02 — `IAnalyticsService.GetDashboardKpisAsync`. Asserts the contract that
/// `admin/index.astro`'s four KPI cards consume: revenue + delta vs prev month,
/// active-clients-30d (de-duplicated), classes-this-week (Mon–Sun, status-filtered),
/// and the payroll-estimate fallback path.
///
/// <para>
/// All tests anchor on a fixed <c>asOfUtc</c> instant so the windows are
/// deterministic and don't drift with wall-clock time. The instant
/// (<c>2026-05-15 12:00 UTC</c>) is a Friday — useful for the week-boundary
/// test which needs to land mid-week to exercise both ends of the window.
/// </para>
/// </summary>
[Collection("Mongo")]
public class AnalyticsServiceTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private AnalyticsService _analytics = null!;
    private IMongoCollection<Attendance> _attendances = null!;
    private IMongoCollection<StaffPayable> _staffPayables = null!;
    private IMongoCollection<OwnerDistribution> _ownerDistributions = null!;

    /// <summary>
    /// Fixed instant: Friday 2026-05-15 12:00 UTC. Mid-week so the week
    /// boundary tests can exercise both Monday-the-11th and Sunday-the-17th.
    /// </summary>
    private static readonly DateTime AsOf = new(2026, 5, 15, 12, 0, 0, DateTimeKind.Utc);

    public AnalyticsServiceTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        // Per-class isolated DB so tests can run in parallel safely. Mirrors
        // the pattern in PaybackSummaryTests.cs / WashoutDistributionTests.cs.
        var dbName = $"analytics_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _analytics = new AnalyticsService(_ctx.Database);

        _attendances = _ctx.GetCollection<Attendance>("Attendances");
        _staffPayables = _ctx.GetCollection<StaffPayable>("StaffPayables");
        _ownerDistributions = _ctx.GetCollection<OwnerDistribution>("OwnerDistributions");
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── Helpers ──────────────────────────────────────────────────────────

    private Task SeedInvoiceAsync(DateTime issueDate, decimal totalNet, string status = "PAID")
        => _ctx.SeedInvoiceAsync(new Invoice
        {
            InvoiceNumber = $"INV-{Guid.NewGuid():N}",
            ClientId = "507f1f77bcf86cd799439011",
            IssueDate = issueDate,
            TotalGross = totalNet,
            TotalNet = totalNet,
            Status = status,
        });

    private Task SeedAttendanceAsync(string clientId, DateTime bookedAt, string status = "BOOKED")
        => _attendances.InsertOneAsync(new Attendance
        {
            ClientId = clientId,
            Status = status,
            BookedAt = bookedAt,
        });

    private Task SeedSessionAsync(DateTime startTime, string status = "COMPLETED", int bookings = 1)
        => _ctx.SeedHeldClassAsync(new CalendarSession
        {
            ClassBlueprintId = "507f1f77bcf86cd799439011",
            InstructorId = "507f1f77bcf86cd799439012",
            StartTime = startTime,
            EndTime = startTime.AddHours(1),
            Capacity = 10,
            CurrentBookings = bookings,
            Status = status,
        });

    private Task SeedStaffPayableAsync(int year, int month, decimal totalPayable, string staffName = "Nhi")
        => _staffPayables.InsertOneAsync(new StaffPayable
        {
            StaffName = staffName,
            Year = year,
            Month = month,
            SalaryAmount = totalPayable,
            TotalPayable = totalPayable,
        });

    private Task SeedOwnerDistributionAsync(int year, int month, decimal totalPayable, string ownerStaffId = "507f1f77bcf86cd799439020")
        => _ownerDistributions.InsertOneAsync(new OwnerDistribution
        {
            OwnerStaffId = ownerStaffId,
            Year = year,
            Month = month,
            AllocationShare = totalPayable,
            TotalPayable = totalPayable,
        });

    // ── Tests ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Revenue_sums_payments_in_current_month_window()
    {
        // In-window, paid → counted.
        await SeedInvoiceAsync(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), 100_000_000m);
        await SeedInvoiceAsync(new DateTime(2026, 5, 30, 23, 0, 0, DateTimeKind.Utc), 50_000_000m);
        // No payment recorded in the window.
        await SeedInvoiceAsync(new DateTime(2026, 5, 10, 12, 0, 0, DateTimeKind.Utc), 999_999_999m, status: "PARTIAL");
        // Previous month, paid → counted into prev (not current).
        await SeedInvoiceAsync(new DateTime(2026, 4, 28, 12, 0, 0, DateTimeKind.Utc), 80_000_000m);
        // Future month → ignored.
        await SeedInvoiceAsync(new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc), 70_000_000m);

        var result = await _analytics.GetDashboardKpisAsync(AsOf);

        result.MonthlyRevenueVnd.Should().Be(150_000_000m);
        result.MonthlyRevenueDeltaPct.Should().Be(87.5m); // (150 - 80) / 80 * 100 = 87.5
    }

    [Fact]
    public async Task Revenue_uses_collection_date_and_excludes_voided_invoices()
    {
        foreach (var status in new[] { "PARTIAL", "VOIDED" })
        {
            await _ctx.SeedInvoiceAsync(new Invoice
            {
                InvoiceNumber = $"INV-{Guid.NewGuid():N}", Status = status,
                IssueDate = AsOf.AddMonths(-1), TotalNet = 500_000m
            }, payment: 200_000m, paymentDate: AsOf);
        }

        (await _analytics.GetDashboardKpisAsync(AsOf)).MonthlyRevenueVnd.Should().Be(200_000m);
    }

    [Fact]
    public async Task Revenue_delta_is_null_when_previous_month_has_zero_revenue()
    {
        // Current month has revenue; previous month has none → divide-by-zero
        // would yield ∞%. The contract is to surface null, which the dashboard
        // renders as a muted "— vs last month" pill.
        await SeedInvoiceAsync(new DateTime(2026, 5, 5, 12, 0, 0, DateTimeKind.Utc), 100_000_000m);

        var result = await _analytics.GetDashboardKpisAsync(AsOf);

        result.MonthlyRevenueVnd.Should().Be(100_000_000m);
        result.MonthlyRevenueDeltaPct.Should().BeNull();
    }

    [Fact]
    public async Task Revenue_delta_is_correctly_negative_when_previous_month_was_higher()
    {
        await SeedInvoiceAsync(new DateTime(2026, 5, 5, 12, 0, 0, DateTimeKind.Utc),  60_000_000m);
        await SeedInvoiceAsync(new DateTime(2026, 4, 5, 12, 0, 0, DateTimeKind.Utc), 100_000_000m);

        var result = await _analytics.GetDashboardKpisAsync(AsOf);

        result.MonthlyRevenueVnd.Should().Be(60_000_000m);
        // (60 - 100) / 100 * 100 = -40
        result.MonthlyRevenueDeltaPct.Should().Be(-40m);
    }

    [Fact]
    public async Task Active_clients_de_duplicates_same_client_across_multiple_attendances()
    {
        // Three attendances by client A in window → counted once.
        var clientA = "507f1f77bcf86cd799439021";
        await SeedAttendanceAsync(clientA, AsOf.AddDays(-1));
        await SeedAttendanceAsync(clientA, AsOf.AddDays(-7));
        await SeedAttendanceAsync(clientA, AsOf.AddDays(-15), status: "CHECKED_IN");
        // One attendance by client B in window → counted.
        var clientB = "507f1f77bcf86cd799439022";
        await SeedAttendanceAsync(clientB, AsOf.AddDays(-3));
        // Cancelled attendance → excluded even though clientC has no other rows.
        var clientC = "507f1f77bcf86cd799439023";
        await SeedAttendanceAsync(clientC, AsOf.AddDays(-2), status: "CANCELLED");
        // Out-of-window (40 days ago) → excluded.
        var clientD = "507f1f77bcf86cd799439024";
        await SeedAttendanceAsync(clientD, AsOf.AddDays(-40));

        var result = await _analytics.GetDashboardKpisAsync(AsOf);

        // A and B counted, C excluded by status, D excluded by window.
        result.ActiveClients30d.Should().Be(2);
    }

    [Fact]
    public async Task Classes_this_week_excludes_cancelled_and_blocked_and_respects_iso_window()
    {
        // AsOf = Friday 2026-05-15. Mon-Sun ISO window: 2026-05-11 00:00 to 2026-05-18 00:00 (exclusive).
        // Neither a scheduled class nor an empty completed class counts.
        await SeedSessionAsync(AsOf, status: "SCHEDULED");
        await SeedSessionAsync(AsOf.AddHours(1), bookings: 0);
        // Multiple attendees still count as one class.
        await SeedSessionAsync(new DateTime(2026, 5, 11,  9, 0, 0, DateTimeKind.Utc));
        await SeedSessionAsync(new DateTime(2026, 5, 14, 18, 0, 0, DateTimeKind.Utc), bookings: 2);
        // Sunday at 23:59 — last second of week → counted.
        await SeedSessionAsync(new DateTime(2026, 5, 17, 23, 59, 0, DateTimeKind.Utc));
        // CANCELLED in window → excluded.
        await SeedSessionAsync(new DateTime(2026, 5, 13, 10, 0, 0, DateTimeKind.Utc), status: "CANCELLED");
        // BLOCKED in window → excluded.
        await SeedSessionAsync(new DateTime(2026, 5, 13, 11, 0, 0, DateTimeKind.Utc), status: "BLOCKED");
        // Sunday-night-of-PREVIOUS-week → excluded (Sunday 2026-05-10 is NOT in this Mon-Sun window).
        await SeedSessionAsync(new DateTime(2026, 5, 10, 23, 0, 0, DateTimeKind.Utc));
        // Next Monday 2026-05-18 00:00 → excluded (window is half-open).
        await SeedSessionAsync(new DateTime(2026, 5, 18,  0, 0, 0, DateTimeKind.Utc));

        var result = await _analytics.GetDashboardKpisAsync(AsOf);

        result.ClassesThisWeek.Should().Be(3);
    }

    [Fact]
    public async Task Payroll_falls_back_to_latest_computed_month_when_current_has_no_rows()
    {
        // No StaffPayable / OwnerDistribution rows for May 2026 (current).
        // Latest computed month: April 2026 with 100M staff + 50M owner = 150M.
        await SeedStaffPayableAsync(2026, 4, 100_000_000m);
        await SeedOwnerDistributionAsync(2026, 4, 50_000_000m);
        // Older month (March) — should NOT win the fallback.
        await SeedStaffPayableAsync(2026, 3, 9_999_999_999m);

        var result = await _analytics.GetDashboardKpisAsync(AsOf);

        result.PayrollEstimateVnd.Should().Be(150_000_000m);
        result.PayrollEstimatePeriodLabel.Should().Be("Apr 2026");
        result.PayrollEstimateIsLatestComputed.Should().BeTrue();
    }

    [Fact]
    public async Task Payroll_uses_current_month_when_rows_exist()
    {
        // Current month (May) has rows → use them, don't fall back.
        await SeedStaffPayableAsync(2026, 5, 30_000_000m);
        await SeedOwnerDistributionAsync(2026, 5, 70_000_000m);
        // Prior month also has rows but is irrelevant when current is populated.
        await SeedStaffPayableAsync(2026, 4, 9_999_999_999m);

        var result = await _analytics.GetDashboardKpisAsync(AsOf);

        result.PayrollEstimateVnd.Should().Be(100_000_000m);
        result.PayrollEstimatePeriodLabel.Should().Be("May 2026");
        result.PayrollEstimateIsLatestComputed.Should().BeFalse();
    }

    [Fact]
    public async Task Empty_db_returns_zeros_and_no_fallback_label()
    {
        var result = await _analytics.GetDashboardKpisAsync(AsOf);

        result.MonthlyRevenueVnd.Should().Be(0m);
        result.MonthlyRevenueDeltaPct.Should().BeNull();
        result.ActiveClients30d.Should().Be(0);
        result.ClassesThisWeek.Should().Be(0);
        result.PayrollEstimateVnd.Should().Be(0m);
        result.PayrollEstimatePeriodLabel.Should().BeEmpty();
        result.PayrollEstimateIsLatestComputed.Should().BeFalse();
        result.ComputedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
    }
}
