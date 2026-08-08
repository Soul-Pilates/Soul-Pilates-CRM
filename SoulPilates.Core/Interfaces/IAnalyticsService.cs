using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SoulPilates.Core.DTOs;

namespace SoulPilates.Core.Interfaces;

/// <summary>
/// Aggregates studio-wide analytics for the admin dashboard and the Phase-3
/// `/admin/analytics` surface.
///
/// <para>
/// This service intentionally lives separate from <see cref="IAccountingService"/>
/// so that month-end accounting concerns (washouts, owner distributions) and
/// daily-glance analytics concerns (KPIs, top-clients) can evolve independently
/// without dragging in each other's risk.
/// </para>
///
/// <para>
/// All read methods are idempotent and side-effect-free. Implementations must
/// never persist to the database from a read &mdash; phantom audit rows on
/// every dashboard load would corrupt the long-tail history.
/// </para>
/// </summary>
public interface IAnalyticsService
{
    /// <summary>
    /// Returns the four top-level KPIs surfaced on `admin/index.astro`
    /// (Monthly Revenue, Active Clients 30d, Classes This Week, Payroll
    /// Estimate). All amounts are VND. Date math is anchored to
    /// <paramref name="asOfUtc"/>; pass <c>DateTime.UtcNow</c> in normal use,
    /// or a fixed instant from tests to control the calendar window.
    /// </summary>
    Task<DashboardKpisDto> GetDashboardKpisAsync(DateTime asOfUtc);

    /// <summary>
    /// Returns up to <paramref name="top"/> clients ranked by their PAID-invoice
    /// revenue in <paramref name="range"/>, descending. Each row carries a
    /// <c>HasPackagePurchase</c> flag so the frontend can split the result
    /// into the SOW §15.2 "with packages" / "without packages" tables without
    /// re-querying. Anonymous (drop-in cash) invoices with <c>ClientId == null</c>
    /// are excluded &mdash; we have no human to rank.
    /// </summary>
    Task<List<TopClientDto>> GetTopClientsAsync(AnalyticsRangeQuery range, int top = 10);

    /// <summary>
    /// Returns the most popular class start-times in <paramref name="range"/>,
    /// bucketed by hour-of-day (UTC). When <paramref name="format"/> is
    /// <c>null</c>, sessions of all formats are aggregated into MIXED rows;
    /// pass <c>"GROUP"</c> or <c>"PRIVATE"</c> to filter. Result is sorted by
    /// <c>BookingCount</c> descending. CANCELLED / BLOCKED sessions are
    /// excluded from <c>SessionsHeld</c>; CANCELLED / NO_SHOW attendances are
    /// excluded from <c>BookingCount</c>.
    /// </summary>
    Task<List<TopClassTimeDto>> GetTopClassTimesAsync(AnalyticsRangeQuery range, string? format = null);

    /// <summary>
    /// Segments the client population into RECURRING / ONE_TIME / DORMANT
    /// buckets and returns the count + revenue contribution of each. Maps to
    /// SOW §15.2 row "Recurring vs. one-time customers". Always returns
    /// exactly three rows in that order.
    ///
    /// <para>
    /// The 90-day cohort window is anchored on <see cref="AnalyticsRangeQuery.EndDate"/>
    /// (not <c>StartDate</c>) — for a "March 2026" view the segmentation
    /// reflects who's recurring as of end-of-March, regardless of how wide
    /// the surrounding revenue window is. Revenue is summed over the supplied
    /// <paramref name="range"/> as for every other analytics surface.
    /// </para>
    ///
    /// <para>
    /// Anonymous / drop-in invoices (<c>ClientId</c> null or 24-zero ObjectId)
    /// contribute no client-bucket but their revenue is also excluded from
    /// <see cref="CustomerSegmentationDto.RevenueShare"/>'s denominator —
    /// share rows total to exactly 100% across RECURRING + ONE_TIME.
    /// </para>
    /// </summary>
    Task<List<CustomerSegmentationDto>> GetCustomerSegmentationAsync(AnalyticsRangeQuery range);

    /// <summary>
    /// Returns the studio's full client population grouped by country of
    /// origin, ranked descending by client count. Maps to SOW §15.3 row
    /// "Country distribution". Reads from <c>Clients</c> (the studio's full
    /// CRM clientele), not <c>CustomerAccounts</c> (auth-side, only
    /// self-registered users) — the analytics universe is everyone the
    /// studio has ever served, not only those who created online accounts.
    ///
    /// <para>
    /// <b>Snapshot semantics — no date window.</b> Country of origin is a
    /// stable client attribute, not a transactional metric. The endpoint
    /// describes the current roster, not "clients-active-in-April"; this
    /// is a deliberate departure from the date-window pattern of every
    /// other analytics surface in this service.
    /// </para>
    ///
    /// <para>
    /// Clients with null / empty / whitespace <c>CountryOfOrigin</c> roll
    /// up into a single <c>"Unknown"</c> row that always sorts last,
    /// regardless of its count. Empty client universe returns an empty
    /// list (not a single zero-share "Unknown" row).
    /// </para>
    /// </summary>
    Task<List<CountryDistributionDto>> GetCountryDistributionAsync();

    /// <summary>
    /// Returns no-show + late-cancel rates per group for completed sessions
    /// in the window. Maps to SOW §15.4 rows "No-show rate" + "Late-cancel
    /// rate" (P3-S06a).
    ///
    /// <para>
    /// <paramref name="groupBy"/> is one of <c>"instructor"</c>,
    /// <c>"blueprint"</c>, or <c>"timeSlot"</c>. Anything else throws
    /// <see cref="ArgumentException"/> — controller-level validation is
    /// expected to reject garbage values before reaching this method.
    /// </para>
    ///
    /// <para>
    /// Only attendances against <c>CalendarSession.Status = "COMPLETED"</c>
    /// count toward the denominator (a session the studio cancelled doesn't
    /// hurt an instructor's no-show rate). <c>RESERVED</c> attendances are
    /// excluded; everything else (<c>BOOKED</c>, <c>CHECKED_IN</c>,
    /// <c>NO_SHOW</c>, <c>LATE_CANCEL</c>, <c>CANCELLED</c>) counts.
    /// </para>
    ///
    /// <para>
    /// The <c>LATE_CANCEL</c> cutoff is settings-driven via
    /// <c>GlobalSettings.CancelWindowHours{Group,Private}</c> — this method
    /// is a pure read-only consumer of the resulting flag (Q3-S06a-1 = A).
    /// </para>
    ///
    /// <para>
    /// Result ordering: descending by <see cref="AttendanceRateDto.NoShowRate"/>,
    /// tie-broken by attendance count descending so the most-trafficked group
    /// surfaces first when rates are equal. Empty window returns an empty list.
    /// </para>
    /// </summary>
    Task<List<AttendanceRateDto>> GetAttendanceRatesAsync(AnalyticsRangeQuery range, string groupBy);

    /// <summary>
    /// Per-blueprint capacity utilisation for completed <b>group</b>
    /// sessions in the window. Maps to SOW §15.4 row "Capacity
    /// utilisation" + §15.2 row "Avg Group Class Occupancy" (P3-S06b).
    ///
    /// <para>
    /// <b>Scope.</b> Only <c>CalendarSession.Status = "COMPLETED"</c> AND
    /// <c>Format = "GROUP"</c> sessions count. Private and Duo formats
    /// have degenerate occupancy (1-on-1 = 0% or 100%) so they're
    /// scoped out — the §15.2 SOW row title is literally
    /// "Avg Group Class Occupancy".
    /// </para>
    ///
    /// <para>
    /// Returns one row per blueprint that had ≥1 completed group session
    /// in the window. Both <c>CapacityRate</c> and <c>BookingFillRate</c>
    /// are populated (Q3-S06b-1 default = surface both). Empty window
    /// returns an empty list.
    /// </para>
    ///
    /// <para>
    /// Result ordering: descending by <c>CapacityRate</c>, tie-broken by
    /// <c>SessionsHeld</c> descending, then <c>BlueprintName</c>
    /// alphabetically — consistent with the AttendanceRates ranking
    /// convention so operators get the same "highest-impact at the top"
    /// cue across cards.
    /// </para>
    /// </summary>
    Task<List<OccupancyDto>> GetOccupancyAsync(AnalyticsRangeQuery range);

    /// <summary>
    /// Booking-lead-time histogram for sessions that started in the
    /// window. Maps to SOW §15.4 row "Booking-lead-time histogram"
    /// (P3-S06b).
    ///
    /// <para>
    /// <b>Population.</b> Per Q3-S06b-3 = (B), only <c>BOOKED</c> +
    /// <c>CHECKED_IN</c> attendances count — the histogram measures
    /// actual attendances, not intentions. <c>CANCELLED</c> /
    /// <c>NO_SHOW</c> / <c>LATE_CANCEL</c> / <c>RESERVED</c> are
    /// excluded.
    /// </para>
    ///
    /// <para>
    /// <b>Bucketing.</b> Per Q3-S06b-2 = (A), five buckets:
    /// <c>SAME_DAY / 1_2_DAYS / 3_7_DAYS / 8_14_DAYS / 15_PLUS_DAYS</c>.
    /// Lead time = <c>session.StartTime - attendance.BookedAt</c>
    /// (negative values clamp to SAME_DAY defensively).
    /// </para>
    ///
    /// <para>
    /// <b>Always returns exactly five rows</b> in
    /// <see cref="BookingLeadTimeBuckets.OrderedKeys"/> order — missing
    /// buckets are emitted with zero counts so the histogram X-axis is
    /// stable across windows. Empty window still returns five zero-count
    /// rows.
    /// </para>
    /// </summary>
    Task<List<BookingLeadTimeDto>> GetBookingLeadTimeAsync(AnalyticsRangeQuery range);

    /// <summary>
    /// Monthly cohort retention matrix for the rolling <paramref name="cohorts"/>
    /// months ending at <c>start-of-current-month</c>. Maps to SOW §15.3 row
    /// "Cohort retention curves" (P4-S08).
    ///
    /// <para>
    /// Cohort assignment per P4-S08-Q1 (default A): the year-month of the
    /// client's first <c>BOOKED</c> or <c>CHECKED_IN</c> <see cref="Entities.Attendance"/>.
    /// Clients who have never attended fall back to the year-month of
    /// <c>Client.CreatedAt</c>; this captures the "registered but never
    /// showed up" subset rather than dropping them silently.
    /// </para>
    ///
    /// <para>
    /// Cell <c>M{offset}</c> for cohort month <c>C</c> covers the half-open
    /// window <c>[C + offset months, C + (offset+1) months)</c>. A client is
    /// counted active in that cell iff they have ≥1 <c>BOOKED</c> or
    /// <c>CHECKED_IN</c> attendance with <c>BookedAt</c> in that window.
    /// </para>
    ///
    /// <para>
    /// <b>Denominator (Q6 = A).</b> Strict cohort size, never rolling. Every
    /// cell in a row reads against the same baseline so the curve is
    /// honest about churn.
    /// </para>
    ///
    /// <para>
    /// <b>Future-cell sentinel.</b> When <c>offset</c> exceeds the number of
    /// completed months between the cohort and now, the cell carries
    /// <see cref="DTOs.CohortRetentionCellDto.RetentionPct"/> <c>= -1</c>.
    /// The UI renders these as muted dashes so the heatmap remains a
    /// stable rectangle while only describing the data we actually have.
    /// </para>
    ///
    /// <para>
    /// Always returns exactly <paramref name="cohorts"/> rows in chronological
    /// order (oldest first); empty cohorts are included with
    /// <c>CohortSize = 0</c> + zero-valued cells. Anonymous attendances
    /// (null / 24-zero <c>ClientId</c>) are excluded everywhere.
    /// </para>
    /// </summary>
    Task<List<CohortRetentionDto>> GetCohortRetentionAsync(int cohorts = 12);

    // ── P6: Extended Analytics (CSV Sheet Parity + Industry Standard) ────────

    /// <summary>
    /// Comprehensive month-summary KPIs matching the CSV Analytics sheet header
    /// (Total Revenue by type, daily averages, new clients, packages sold, class
    /// counts, occupancy, outstanding credits, monthly projection). Single-call
    /// for the entire analytics KPI row.
    /// </summary>
    Task<MonthSummaryKpisDto> GetMonthSummaryAsync(AnalyticsRangeQuery range);

    /// <summary>
    /// Per-month class tally over the window: group, private and total classes
    /// the studio actually taught each studio-local calendar month (COMPLETED,
    /// non-freelance sessions with at least one arrived/checked-in attendee).
    /// Ordered oldest → newest; months with no classes are omitted.
    /// </summary>
    Task<List<MonthlyClassCountDto>> GetMonthlyClassCountsAsync(AnalyticsRangeQuery range);

    /// <summary>
    /// Compact business snapshot (revenue, profit, new clients, classes,
    /// packages, bookings) for any window — powers the dashboard Business
    /// Summary widget's Today / Week / Month toggle. Profit is
    /// Revenue − Expenses − Commissions.
    /// </summary>
    Task<BusinessSummaryDto> GetBusinessSummaryAsync(AnalyticsRangeQuery range);

    /// <summary>
    /// Daily time-series of revenue, classes, or profit for charting.
    /// <paramref name="metric"/> ∈ { "revenue", "classes", "profit" }.
    /// </summary>
    Task<List<DailyTimeSeriesDto>> GetDailyTimeSeriesAsync(AnalyticsRangeQuery range, string metric);

    /// <summary>
    /// Revenue breakdown by product type (single-class, package, merchandise,
    /// rental). Maps to the CSV Analytics sheet revenue rows.
    /// </summary>
    Task<RevenueBreakdownDto> GetRevenueBreakdownAsync(AnalyticsRangeQuery range);

    /// <summary>
    /// Per-instructor class count and booking metrics for a date window.
    /// Maps to CSV Analytics sheet "Total Classes per Instructor".
    /// </summary>
    Task<List<InstructorPerformanceDto>> GetInstructorPerformanceAsync(AnalyticsRangeQuery range);

    /// <summary>
    /// Booking-source distribution (ONLINE / WALK_IN / ADMIN) for a date window.
    /// Industry-standard funnel metric.
    /// </summary>
    Task<List<BookingSourceDistributionDto>> GetBookingSourceDistributionAsync(AnalyticsRangeQuery range);

    /// <summary>
    /// Payment-method distribution (PACKAGE_CREDIT / STRIPE_DEPOSIT / STRIPE_FULL /
    /// PAY_AT_STUDIO) for a date window. Industry-standard revenue-channel metric.
    /// </summary>
    Task<List<PaymentMethodDistributionDto>> GetPaymentMethodDistributionAsync(AnalyticsRangeQuery range);

    /// <summary>
    /// Monthly revenue vs expenses for the current year. Powers the admin
    /// dashboard chart (replaces the hardcoded placeholder data).
    /// </summary>
    Task<List<MonthlyRevenueExpenseDto>> GetYearlyRevenueExpenseAsync(int year);

    /// <summary>
    /// Forecasted revenue from UPCOMING bookings for four studio-local windows —
    /// today, tomorrow, this week (ISO/Mon-anchored) and this month — anchored on
    /// <paramref name="asOfUtc"/>. Each window counts only what is still to come
    /// (its lower bound is <c>max(windowStart, asOfUtc)</c>).
    ///
    /// <para>
    /// <b>Credit-covered = 0 rule.</b> A booking by a client who will pay with a
    /// package credit for that class type contributes <b>zero</b> forecast revenue
    /// (already paid). "Will pay with a credit" means either the booking is flagged
    /// <c>PACKAGE_CREDIT</c> / carries a <c>PackageInstanceId</c>, or the client
    /// still holds an active, unexpired package credit covering that class's format
    /// bucket (GROUP/MAT → GROUP credits, PRIVATE/DUO → PRIVATE credits). Balances
    /// are consumed chronologically, so a client with N credits and more than N
    /// upcoming bookings only zeroes N of them; the remainder are charged at the
    /// session's drop-in price (its snapshot, else the live blueprint price).
    /// </para>
    /// </summary>
    Task<RevenueForecastDto> GetRevenueForecastAsync(DateTime asOfUtc);

    /// <summary>
    /// Show-rate (attended ÷ booked) for NEW vs RECURRING clients over the window.
    ///
    /// <para>
    /// <b>Booked</b> = finalized attendances whose session started in the window
    /// (CHECKED_IN / ARRIVED / NO_SHOW); still-future and cancelled/late-cancel/
    /// rescheduled rows are excluded. <b>Attended</b> = CHECKED_IN / ARRIVED.
    /// </para>
    ///
    /// <para>
    /// <b>NEW</b> = the client had no prior attended class before that session's
    /// start (first-ever visit); <b>RECURRING</b> = they had ≥1 prior attended
    /// class. Classified per attendance from the client's history at class time.
    /// Anonymous rows are excluded.
    /// </para>
    /// </summary>
    Task<ShowRateDto> GetShowRateAsync(AnalyticsRangeQuery range);
}
