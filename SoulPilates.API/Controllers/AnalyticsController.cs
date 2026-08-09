using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Interfaces;

namespace SoulPilates.API.Controllers;

/// <summary>
/// Read-only analytics endpoints. Phase 3 introduces this controller with the
/// dashboard-KPI surface (P3-S02 / SOW §15.1); subsequent slices add
/// top-clients, top-class-times (P3-S03), recurring-vs-one-time, country
/// distribution, and operational analytics on top of the same
/// <see cref="IAnalyticsService"/>.
///
/// <para>
/// All endpoints are <c>Admin</c>-gated. The dashboard fetches without any
/// "ETag" / cache headers — values change at most a few times per day so the
/// browser's default freshness behaviour is sufficient.
/// </para>
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Admin,Accountant")]
public class AnalyticsController : ControllerBase
{
    private static readonly HashSet<string> AllowedFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "GROUP", "PRIVATE", "DUO",
    };

    private readonly IAnalyticsService _analyticsService;
    private readonly ISettingsService _settingsService;

    public AnalyticsController(IAnalyticsService analyticsService, ISettingsService settingsService)
    {
        _analyticsService = analyticsService;
        _settingsService = settingsService;
    }

    /// <summary>
    /// Top-of-dashboard KPIs: monthly revenue + delta, active-clients-30d,
    /// classes-this-week, payroll-estimate (with fallback to latest computed
    /// month). All amounts in VND. Anchored on server <c>UtcNow</c>.
    /// </summary>
    [HttpGet("dashboard-kpis")]
    public async Task<IActionResult> GetDashboardKpis()
    {
        var dto = await _analyticsService.GetDashboardKpisAsync(DateTime.UtcNow);
        return Ok(dto);
    }

    /// <summary>
    /// Top clients by PAID-invoice revenue in <c>[startDate, endDate)</c>.
    /// Returns up to <paramref name="top"/> rows (default 10, capped at 50 to
    /// avoid runaway responses). Each row carries a <c>HasPackagePurchase</c>
    /// flag so the frontend can split the result into the SOW §15.2
    /// "with-packages" / "without-packages" tables without re-querying.
    /// </summary>
    [HttpGet("top-clients")]
    public async Task<IActionResult> GetTopClients(
        [FromQuery] DateTime startDate,
        [FromQuery] DateTime endDate,
        [FromQuery] int top = 10)
    {
        var range = new AnalyticsRangeQuery
        {
            StartDate = DateTime.SpecifyKind(startDate, DateTimeKind.Utc),
            EndDate = DateTime.SpecifyKind(endDate, DateTimeKind.Utc),
        };
        var (ok, reason) = range.Validate();
        if (!ok) return BadRequest(new { error = reason });

        // Defensive cap: a UI bug or a malformed request shouldn't be able to
        // ask for 10,000 rows. Service-side `top <= 0` guard handles the floor.
        if (top > 50) top = 50;

        var rows = await _analyticsService.GetTopClientsAsync(range, top);
        return Ok(rows);
    }

    /// <summary>
    /// Most popular class start-times in <c>[startDate, endDate)</c>, bucketed
    /// by hour-of-day (UTC). Optional <paramref name="format"/> filter narrows
    /// to GROUP / PRIVATE / DUO; unknown values return 400 to make typos
    /// visible rather than silently producing empty results.
    /// </summary>
    [HttpGet("top-class-times")]
    public async Task<IActionResult> GetTopClassTimes(
        [FromQuery] DateTime startDate,
        [FromQuery] DateTime endDate,
        [FromQuery] string? format = null)
    {
        var range = new AnalyticsRangeQuery
        {
            StartDate = DateTime.SpecifyKind(startDate, DateTimeKind.Utc),
            EndDate = DateTime.SpecifyKind(endDate, DateTimeKind.Utc),
        };
        var (ok, reason) = range.Validate();
        if (!ok) return BadRequest(new { error = reason });

        // Allow null/empty (= no filter); reject unknown values so a typo
        // surfaces immediately to the operator.
        string? normalisedFormat = null;
        if (!string.IsNullOrWhiteSpace(format))
        {
            if (!AllowedFormats.Contains(format))
            {
                return BadRequest(new { error = $"format must be one of: GROUP, PRIVATE, DUO. Got '{format}'." });
            }
            normalisedFormat = format.ToUpperInvariant();
        }

        var rows = await _analyticsService.GetTopClassTimesAsync(range, normalisedFormat);
        return Ok(rows);
    }

    /// <summary>
    /// Customer-mix segmentation for <c>[startDate, endDate)</c>. Returns
    /// exactly three rows in fixed order: <c>RECURRING</c>, <c>ONE_TIME</c>,
    /// <c>DORMANT</c>. The 90-day cohort window is anchored on
    /// <paramref name="endDate"/> per the spec. See
    /// <see cref="IAnalyticsService.GetCustomerSegmentationAsync"/> for the
    /// segmentation rules and revenue-share denominator (Q3-S04-2 = (A) —
    /// recurring + one-time only; dormant excluded).
    /// </summary>
    [HttpGet("customer-segmentation")]
    public async Task<IActionResult> GetCustomerSegmentation(
        [FromQuery] DateTime startDate,
        [FromQuery] DateTime endDate)
    {
        var range = new AnalyticsRangeQuery
        {
            StartDate = DateTime.SpecifyKind(startDate, DateTimeKind.Utc),
            EndDate = DateTime.SpecifyKind(endDate, DateTimeKind.Utc),
        };
        var (ok, reason) = range.Validate();
        if (!ok) return BadRequest(new { error = reason });

        var rows = await _analyticsService.GetCustomerSegmentationAsync(range);
        return Ok(rows);
    }

    /// <summary>
    /// All-time client distribution by country of origin (SOW §15.3 row
    /// "Country distribution"). Returns the full ranked list descending by
    /// count, with a single <c>"Unknown"</c> row pinned to the bottom for
    /// clients with null / empty / whitespace <c>CountryOfOrigin</c>.
    ///
    /// <para>
    /// Intentionally <b>parameterless</b> — country of origin is a stable
    /// client attribute, not a transactional metric, so date-windowing
    /// would mislead the operator. The dashboard renders top-N + "Other"
    /// rollup client-side; the API returns the full list so a future CSV
    /// export gets every country.
    /// </para>
    /// </summary>
    [HttpGet("country-distribution")]
    public async Task<IActionResult> GetCountryDistribution()
    {
        var rows = await _analyticsService.GetCountryDistributionAsync();
        return Ok(rows);
    }

    /// <summary>
    /// Mirrors the static allow-list pattern used for `format` above —
    /// keeps validation a single-line `Contains` check and surfaces a
    /// clean 400 reason to the frontend instead of a 500 from the
    /// service-layer guard.
    /// </summary>
    private static readonly HashSet<string> AllowedGroupBy =
        new(StringComparer.OrdinalIgnoreCase) { "instructor", "blueprint", "timeSlot" };

    /// <summary>
    /// No-show + late-cancel rates per group for completed sessions in
    /// <c>[startDate, endDate)</c>. Maps to SOW §15.4 rows "No-show rate"
    /// + "Late-cancel rate" (P3-S06a).
    ///
    /// <para>
    /// <c>groupBy</c> ∈ <c>{ instructor, blueprint, timeSlot }</c>; anything
    /// else is rejected with a 400 before reaching the service. The service
    /// also guards independently in case a future internal caller bypasses
    /// the controller.
    /// </para>
    /// </summary>
    [HttpGet("attendance-rates")]
    public async Task<IActionResult> GetAttendanceRates(
        [FromQuery] DateTime startDate,
        [FromQuery] DateTime endDate,
        [FromQuery] string groupBy)
    {
        if (string.IsNullOrWhiteSpace(groupBy) || !AllowedGroupBy.Contains(groupBy))
        {
            return BadRequest(new { error = $"groupBy must be one of: instructor, blueprint, timeSlot. Got '{groupBy}'." });
        }

        var range = new AnalyticsRangeQuery
        {
            StartDate = DateTime.SpecifyKind(startDate, DateTimeKind.Utc),
            EndDate = DateTime.SpecifyKind(endDate, DateTimeKind.Utc),
        };
        var (ok, reason) = range.Validate();
        if (!ok) return BadRequest(new { error = reason });

        var rows = await _analyticsService.GetAttendanceRatesAsync(range, groupBy);
        return Ok(rows);
    }

    /// <summary>
    /// Per-blueprint capacity utilisation for completed group sessions in
    /// <c>[startDate, endDate)</c>. Maps to SOW §15.4 row "Capacity
    /// utilisation" + §15.2 row "Avg Group Class Occupancy" (P3-S06b).
    ///
    /// <para>
    /// Returns one row per <c>ClassBlueprint</c> that had ≥1 completed
    /// <b>group</b> session in the window (Private / Duo are scoped out
    /// — see <see cref="IAnalyticsService.GetOccupancyAsync"/>). Each row
    /// carries both <c>CapacityRate</c> and <c>BookingFillRate</c> so
    /// the frontend can show paired bars without a follow-up call.
    /// </para>
    /// </summary>
    [HttpGet("occupancy")]
    public async Task<IActionResult> GetOccupancy(
        [FromQuery] DateTime startDate,
        [FromQuery] DateTime endDate)
    {
        var range = new AnalyticsRangeQuery
        {
            StartDate = DateTime.SpecifyKind(startDate, DateTimeKind.Utc),
            EndDate = DateTime.SpecifyKind(endDate, DateTimeKind.Utc),
        };
        var (ok, reason) = range.Validate();
        if (!ok) return BadRequest(new { error = reason });

        var rows = await _analyticsService.GetOccupancyAsync(range);
        return Ok(rows);
    }

    /// <summary>
    /// Booking-lead-time histogram for sessions that started in
    /// <c>[startDate, endDate)</c>. Maps to SOW §15.4 row "Booking-lead
    /// -time histogram" (P3-S06b).
    ///
    /// <para>
    /// <b>Always returns exactly five rows</b> in canonical order
    /// (<c>SAME_DAY → 15_PLUS_DAYS</c>) so the frontend can render a
    /// stable five-bar histogram even when the window is empty —
    /// missing buckets come back with <c>BookingCount = 0</c>.
    /// </para>
    ///
    /// <para>
    /// Population is restricted to <c>BOOKED</c> + <c>CHECKED_IN</c>
    /// attendances (Q3-S06b-3 = B); cancelled bookings are excluded
    /// from the histogram so it reflects actual attendances rather
    /// than booking intent.
    /// </para>
    /// </summary>
    [HttpGet("booking-lead-time")]
    public async Task<IActionResult> GetBookingLeadTime(
        [FromQuery] DateTime startDate,
        [FromQuery] DateTime endDate)
    {
        var range = new AnalyticsRangeQuery
        {
            StartDate = DateTime.SpecifyKind(startDate, DateTimeKind.Utc),
            EndDate = DateTime.SpecifyKind(endDate, DateTimeKind.Utc),
        };
        var (ok, reason) = range.Validate();
        if (!ok) return BadRequest(new { error = reason });

        var rows = await _analyticsService.GetBookingLeadTimeAsync(range);
        return Ok(rows);
    }

    /// <summary>
    /// Monthly cohort retention matrix for the rolling
    /// <paramref name="cohorts"/>-month window ending at the start of the
    /// current month. Maps to SOW §15.3 row "Cohort retention curves"
    /// (P4-S08).
    ///
    /// <para>
    /// Always returns exactly <paramref name="cohorts"/> rows in
    /// chronological order. Each row carries <paramref name="cohorts"/>
    /// cells (M0…M{cohorts-1}); future cells use a
    /// <c>RetentionPct = -1</c> sentinel that the UI renders as muted
    /// dashes.
    /// </para>
    ///
    /// <para>
    /// <paramref name="cohorts"/> is clamped to [1, 24]; out-of-range
    /// inputs return 400 to make the contract visible to the operator.
    /// Snapshot semantics — independent of any date-range picker since
    /// the retention curve is anchored on "now".
    /// </para>
    /// </summary>
    [HttpGet("cohort-retention")]
    public async Task<IActionResult> GetCohortRetention([FromQuery] int cohorts = 12)
    {
        if (cohorts < 1 || cohorts > 24)
        {
            return BadRequest(new { error = "cohorts must be between 1 and 24." });
        }
        var rows = await _analyticsService.GetCohortRetentionAsync(cohorts);
        return Ok(rows);
    }

    // ── P6: Extended Analytics Endpoints ────────────────────────────────────

    /// <summary>
    /// Comprehensive month-summary KPIs matching the CSV Analytics sheet header.
    /// Single call for the entire month-level KPI row (revenue by type, daily
    /// averages, new clients, packages sold, class counts, occupancy, etc.).
    /// </summary>
    [HttpGet("month-summary")]
    public async Task<IActionResult> GetMonthSummary(
        [FromQuery] DateTime startDate,
        [FromQuery] DateTime endDate)
    {
        var range = new AnalyticsRangeQuery { StartDate = startDate, EndDate = endDate };
        var dto = await _analyticsService.GetMonthSummaryAsync(range);
        return Ok(dto);
    }

    /// <summary>
    /// Per-month class tally over <c>[startDate, endDate)</c>: group, private and
    /// total classes the studio actually taught each studio-local month.
    /// </summary>
    [HttpGet("monthly-class-counts")]
    public async Task<IActionResult> GetMonthlyClassCounts(
        [FromQuery] DateTime startDate,
        [FromQuery] DateTime endDate)
    {
        var range = new AnalyticsRangeQuery
        {
            StartDate = DateTime.SpecifyKind(startDate, DateTimeKind.Utc),
            EndDate = DateTime.SpecifyKind(endDate, DateTimeKind.Utc),
        };
        var (ok, reason) = range.Validate();
        if (!ok) return BadRequest(new { error = reason });

        var dto = await _analyticsService.GetMonthlyClassCountsAsync(range);
        return Ok(dto);
    }

    /// <summary>
    /// Compact business snapshot (revenue, profit, new clients, classes,
    /// packages, bookings) for any window — Today / This Week / This Month.
    /// </summary>
    [HttpGet("business-summary")]
    public async Task<IActionResult> GetBusinessSummary(
        [FromQuery] DateTime startDate,
        [FromQuery] DateTime endDate)
    {
        var range = new AnalyticsRangeQuery { StartDate = startDate, EndDate = endDate };
        var dto = await _analyticsService.GetBusinessSummaryAsync(range);
        return Ok(dto);
    }

    /// <summary>
    /// Daily time-series for charting (revenue / classes / profit toggle).
    /// </summary>
    [HttpGet("daily-time-series")]
    public async Task<IActionResult> GetDailyTimeSeries(
        [FromQuery] DateTime startDate,
        [FromQuery] DateTime endDate,
        [FromQuery] string metric = "revenue")
    {
        var range = new AnalyticsRangeQuery { StartDate = startDate, EndDate = endDate };
        try
        {
            var rows = await _analyticsService.GetDailyTimeSeriesAsync(range, metric);
            return Ok(rows);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Revenue breakdown by product type (single-class, package, merchandise,
    /// rental) for a date window.
    /// </summary>
    [HttpGet("revenue-breakdown")]
    public async Task<IActionResult> GetRevenueBreakdown(
        [FromQuery] DateTime startDate,
        [FromQuery] DateTime endDate)
    {
        var range = new AnalyticsRangeQuery { StartDate = startDate, EndDate = endDate };
        var dto = await _analyticsService.GetRevenueBreakdownAsync(range);
        return Ok(dto);
    }

    /// <summary>
    /// Per-instructor class count and booking metrics for a date window.
    /// </summary>
    [HttpGet("instructor-performance")]
    public async Task<IActionResult> GetInstructorPerformance(
        [FromQuery] DateTime startDate,
        [FromQuery] DateTime endDate)
    {
        var range = new AnalyticsRangeQuery { StartDate = startDate, EndDate = endDate };
        var rows = await _analyticsService.GetInstructorPerformanceAsync(range);
        return Ok(rows);
    }

    /// <summary>
    /// Booking-source distribution (ONLINE / WALK_IN / ADMIN) for a date window.
    /// </summary>
    [HttpGet("booking-source-distribution")]
    public async Task<IActionResult> GetBookingSourceDistribution(
        [FromQuery] DateTime startDate,
        [FromQuery] DateTime endDate)
    {
        var range = new AnalyticsRangeQuery { StartDate = startDate, EndDate = endDate };
        var rows = await _analyticsService.GetBookingSourceDistributionAsync(range);
        return Ok(rows);
    }

    /// <summary>
    /// Payment-method distribution for a date window.
    /// </summary>
    [HttpGet("payment-method-distribution")]
    public async Task<IActionResult> GetPaymentMethodDistribution(
        [FromQuery] DateTime startDate,
        [FromQuery] DateTime endDate)
    {
        var range = new AnalyticsRangeQuery { StartDate = startDate, EndDate = endDate };
        var rows = await _analyticsService.GetPaymentMethodDistributionAsync(range);
        return Ok(rows);
    }

    /// <summary>
    /// Forecasted revenue from upcoming bookings for today / tomorrow / this week /
    /// this month (studio-local windows), anchored on server <c>UtcNow</c>.
    /// Bookings the client will pay for with a package credit contribute 0 (already
    /// paid); only chargeable (drop-in / no covering credit) bookings count, at the
    /// session's drop-in price. Snapshot semantics — independent of the month picker.
    /// </summary>
    [HttpGet("revenue-forecast")]
    public async Task<IActionResult> GetRevenueForecast()
    {
        var dto = await _analyticsService.GetRevenueForecastAsync(DateTime.UtcNow);
        return Ok(dto);
    }

    /// <summary>
    /// Show-rate (attended ÷ booked) split into NEW vs RECURRING clients for
    /// <c>[startDate, endDate)</c>. See
    /// <see cref="IAnalyticsService.GetShowRateAsync"/> for the cohort + booked
    /// definitions.
    /// </summary>
    [HttpGet("show-rate")]
    public async Task<IActionResult> GetShowRate(
        [FromQuery] DateTime startDate,
        [FromQuery] DateTime endDate)
    {
        var range = new AnalyticsRangeQuery
        {
            StartDate = DateTime.SpecifyKind(startDate, DateTimeKind.Utc),
            EndDate = DateTime.SpecifyKind(endDate, DateTimeKind.Utc),
        };
        var (ok, reason) = range.Validate();
        if (!ok) return BadRequest(new { error = reason });

        var dto = await _analyticsService.GetShowRateAsync(range);
        return Ok(dto);
    }

    /// <summary>
    /// Monthly revenue vs expenses for the given year. Powers the admin
    /// dashboard chart with live data (replaces hardcoded placeholders).
    /// </summary>
    [HttpGet("yearly-revenue-expense")]
    public async Task<IActionResult> GetYearlyRevenueExpense([FromQuery] int? year = null)
    {
        var y = year ?? DateTime.UtcNow.Year;
        var rows = await _analyticsService.GetYearlyRevenueExpenseAsync(y);
        return Ok(rows);
    }

    /// <summary>
    /// Public endpoint (no auth) for retrieving the Google Analytics
    /// Measurement ID for the customer-facing pages. Returns only the
    /// measurement ID and event-tracking toggle — no other settings leak.
    /// </summary>
    [HttpGet("ga-config")]
    [AllowAnonymous]
    public async Task<IActionResult> GetGaConfig()
    {
        var settings = await _settingsService.GetAsync(default);
        return Ok(new
        {
            measurementId = settings.GoogleAnalyticsMeasurementId ?? "",
            enableEventTracking = settings.EnableGoogleAnalyticsEventTracking,
        });
    }
}
