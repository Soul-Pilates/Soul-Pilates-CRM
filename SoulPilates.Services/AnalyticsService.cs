using System.Globalization;
using MongoDB.Driver;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

/// <summary>
/// Mongo-backed analytics service. Owns the read-only aggregations that power
/// the admin dashboard's KPI cards (P3-S02 / SOW §15.1) and, in later slices,
/// the `/admin/analytics` page (P3-S03+).
///
/// <para>
/// Strict contract: <strong>every method on this service is read-only and
/// side-effect-free</strong>. Persisting from a dashboard load would corrupt
/// the long-tail history with phantom audit rows, so we never call
/// <c>InsertOneAsync</c> / <c>ReplaceOneAsync</c> / <c>UpdateManyAsync</c>
/// from anywhere in this file. Domain logic that needs to mutate state lives
/// in <see cref="IAccountingService"/> / <see cref="IPayrollService"/> instead.
/// </para>
/// </summary>
public class AnalyticsService : IAnalyticsService
{
    private readonly IMongoCollection<Invoice> _invoices;
    private readonly IMongoCollection<Attendance> _attendances;
    private readonly IMongoCollection<CalendarSession> _sessions;
    private readonly IMongoCollection<StaffPayable> _staffPayables;
    private readonly IMongoCollection<OwnerDistribution> _ownerDistributions;
    private readonly IMongoCollection<Client> _clients;
    private readonly IMongoCollection<Product> _products;
    private readonly IMongoCollection<Expense> _expenses;
    private readonly IMongoCollection<ClientPackage> _clientPackages;
    private readonly IMongoCollection<Payment> _payments;
    private readonly IMongoCollection<ClassBlueprint> _blueprints;
    // Optional — used only by the dashboard Business Summary to fold instructor
    // commissions into profit. Null in unit tests that construct the service
    // with just a Mongo context.
    private readonly IPayrollService? _payroll;

    // Sentinel for an unset Mongo ObjectId reference. P2-S05 schema treats
    // `Invoice.ClientId` as non-nullable string, so drop-in / anonymous sales
    // either omit the field (deserialised as empty string) or store the
    // 24-zero ObjectId. Both are treated as "no human to rank" in Top Clients.
    private const string EmptyObjectId = "000000000000000000000000";

    // Attendance-status vocabularies, kept in one place so analytics agrees with
    // the rest of the domain. "ARRIVED" is a live synonym for "CHECKED_IN" (see
    // SessionCompletionBackgroundService + ReceptionistKpiService) — a session is
    // marked COMPLETED when it has at least one CHECKED_IN or ARRIVED attendee, so
    // analytics must treat both as "attended" or it undercounts every check-in,
    // occupancy and "class actually ran" metric.
    private static readonly string[] AttendedStatuses = { "CHECKED_IN", "ARRIVED" };
    // Active (non-cancelled, non-no-show) bookings: booked, or showed up.
    private static readonly string[] ActiveBookedStatuses = { "BOOKED", "CHECKED_IN", "ARRIVED" };
    // Upcoming, still-billable bookings for the revenue forecast: a seat is held
    // (RESERVED) or confirmed (BOOKED) on a future session. CANCELLED / LATE_CANCEL /
    // NO_SHOW / RESCHEDULED never bill, so they are excluded from the forecast.
    private static readonly string[] UpcomingBookedStatuses = { "RESERVED", "BOOKED" };
    // Finalized attendance outcomes used by the show-rate denominator: the class
    // ran and the client either showed up (attended) or did not (NO_SHOW).
    private static readonly string[] FinalizedShowStatuses = { "CHECKED_IN", "ARRIVED", "NO_SHOW" };

    // Soul Pilates operates in Vietnam (Asia/Ho_Chi_Minh — UTC+7, no DST). The
    // revenue-forecast windows ("today", "tomorrow", "this week", "this month")
    // are studio-LOCAL calendar windows, so we shift into local time to find the
    // day/week/month boundaries and shift them back to UTC for the query — every
    // timestamp in Mongo is stored in UTC.
    private static readonly TimeSpan StudioUtcOffset = TimeSpan.FromHours(7);

    public AnalyticsService(MongoDbContext dbContext, IPayrollService? payroll = null)
    {
        _payroll = payroll;
        _invoices = dbContext.GetCollection<Invoice>("Invoices");
        _attendances = dbContext.GetCollection<Attendance>("Attendances");
        _sessions = dbContext.GetCollection<CalendarSession>("CalendarSessions");
        _staffPayables = dbContext.GetCollection<StaffPayable>("StaffPayables");
        _ownerDistributions = dbContext.GetCollection<OwnerDistribution>("OwnerDistributions");
        _clients = dbContext.GetCollection<Client>("Clients");
        _products = dbContext.GetCollection<Product>("Products");
        _expenses = dbContext.GetCollection<Expense>("Expenses");
        _clientPackages = dbContext.GetCollection<ClientPackage>("ClientPackages");
        _payments = dbContext.GetCollection<Payment>("Payments");
        _blueprints = dbContext.GetCollection<ClassBlueprint>("ClassBlueprints");
    }

    public async Task<DashboardKpisDto> GetDashboardKpisAsync(DateTime asOfUtc)
    {
        // Single anchor: every "this month" / "this week" computation derives
        // from the same instant so the four KPIs are internally consistent
        // even if the call straddles a midnight UTC tick.
        var monthStart = new DateTime(asOfUtc.Year, asOfUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var nextMonthStart = monthStart.AddMonths(1);
        var prevMonthStart = monthStart.AddMonths(-1);
        var weekStart = StartOfIsoWeek(asOfUtc);
        var weekEnd = weekStart.AddDays(7);          // Monday-inclusive, next-Monday-exclusive
        var thirtyDaysAgo = asOfUtc.AddDays(-30);

        var (revenueCurrent, revenuePrev, deltaPct, onlineFeesCurrent) = await ComputeRevenueAsync(monthStart, nextMonthStart, prevMonthStart);
        var activeClients = await CountActiveClientsAsync(thirtyDaysAgo);
        var classesThisWeek = await CountClassesThisWeekAsync(weekStart, weekEnd);
        var (payrollVnd, payrollLabel, payrollIsLatest) = await ComputePayrollEstimateAsync(asOfUtc.Year, asOfUtc.Month);

        return new DashboardKpisDto
        {
            MonthlyRevenueVnd = revenueCurrent,
            MonthlyRevenueDeltaPct = deltaPct,
            OnlineFeesReceivedVnd = onlineFeesCurrent,
            ActiveClients30d = activeClients,
            ClassesThisWeek = classesThisWeek,
            PayrollEstimateVnd = payrollVnd,
            PayrollEstimatePeriodLabel = payrollLabel,
            PayrollEstimateIsLatestComputed = payrollIsLatest,
            ComputedAt = DateTime.UtcNow,
        };
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Sums <c>Invoice.TotalNet</c> for paid invoices in the current month and
    /// the previous month, then computes the delta-vs-previous as a percentage.
    /// Returns <c>null</c> for the delta when the previous month had zero
    /// revenue &mdash; an &infin;% jump is meaningless on a fresh DB and would
    /// be more misleading than a dash on the dashboard.
    /// </summary>
    private async Task<(decimal current, decimal previous, decimal? deltaPct, decimal feesCurrent)> ComputeRevenueAsync(
        DateTime monthStart, DateTime nextMonthStart, DateTime prevMonthStart)
    {
        var (current, feesCurrent) = await SumCollectedAsync(monthStart, nextMonthStart);
        var (previous, _) = await SumCollectedAsync(prevMonthStart, monthStart);

        // Divide-by-zero guard. Previous == 0 means the dashboard's first-ever
        // month — we can't express "infinite growth" honestly, so return null
        // and let the frontend render a muted "— vs last month" pill.
        decimal? deltaPct = previous == 0
            ? (decimal?)null
            : Math.Round((current - previous) / previous * 100m, 1, MidpointRounding.AwayFromZero);

        return (current, previous, deltaPct, feesCurrent);
    }

    /// <summary>
    /// Cash actually collected in <c>[start, end)</c>, split into studio revenue
    /// and the "VAT (online only)" pass-through fee. Sums payments whose linked
    /// invoice still EXISTS and is not VOIDED (guards against orphan payments
    /// inflating the figure). The online fee is NOT studio revenue — it's a
    /// pass-through surcharge — so each payment is apportioned by the invoice's
    /// fee ratio: revenue gets the base share, fees get the fee share. This is
    /// exact for fully-paid invoices and apportions correctly for partial ones.
    /// </summary>
    private async Task<(decimal revenue, decimal fees)> SumCollectedAsync(DateTime start, DateTime end)
    {
        var payments = await _payments
            .Find(Builders<Payment>.Filter.And(
                Builders<Payment>.Filter.Gte(p => p.PaymentDate, start),
                Builders<Payment>.Filter.Lt(p => p.PaymentDate, end)))
            .Project(p => new PaymentRevenueRow { InvoiceId = p.InvoiceId, AmountPaid = p.AmountPaid })
            .ToListAsync();
        if (payments.Count == 0) return (0m, 0m);

        var invoiceIds = payments
            .Where(p => !string.IsNullOrEmpty(p.InvoiceId))
            .Select(p => p.InvoiceId!)
            .Distinct()
            .ToList();

        // Fee ratio per valid (non-voided) invoice = OnlineFeeAmount / TotalNet.
        var feeRatioByInvoice = await FeeRatioByInvoiceAsync(invoiceIds);

        decimal revenue = 0m, fees = 0m;
        foreach (var p in payments)
        {
            if (string.IsNullOrEmpty(p.InvoiceId) || !feeRatioByInvoice.TryGetValue(p.InvoiceId, out var ratio))
                continue; // orphan / voided invoice — excluded entirely
            var fee = p.AmountPaid * ratio;
            fees += fee;
            revenue += p.AmountPaid - fee;
        }
        return (revenue, fees);
    }

    private sealed class PaymentRevenueRow
    {
        public string? InvoiceId { get; set; }
        public decimal AmountPaid { get; set; }
    }

    /// <summary>
    /// The share of a paid amount that is the online (Stripe) pass-through fee, NOT
    /// studio revenue: <c>OnlineFeeAmount / TotalNet</c>, clamped to <c>[0,1]</c>.
    /// This is the ONE definition of "how much of a payment is the online fee"; every
    /// revenue surface multiplies a collected amount by <c>(1 - ratio)</c> so the fee
    /// is excluded from revenue identically. The fee itself is still stored on and
    /// printed on the invoice — only the REVENUE metric nets it out.
    /// </summary>
    private static decimal OnlineFeeRatio(decimal onlineFeeAmount, decimal totalNet) =>
        totalNet > 0m ? Math.Clamp(onlineFeeAmount / totalNet, 0m, 1m) : 0m;

    /// <summary>
    /// Map of invoice id → online-fee ratio (see <see cref="OnlineFeeRatio"/>) for the
    /// given ids, excluding VOIDED invoices. Revenue surfaces that only have Payment
    /// rows (no loaded invoices) use this to net the fee out of each payment, staying
    /// consistent with <see cref="SumCollectedAsync"/>. An id absent from the map (a
    /// voided or orphaned invoice) is left to the caller's existing inclusion rule.
    /// </summary>
    private async Task<Dictionary<string, decimal>> FeeRatioByInvoiceAsync(IEnumerable<string?> invoiceIds)
    {
        var ids = invoiceIds
            .Where(id => !string.IsNullOrEmpty(id))
            .Select(id => id!)
            .Distinct()
            .ToList();
        if (ids.Count == 0) return new Dictionary<string, decimal>();
        return (await _invoices
                .Find(Builders<Invoice>.Filter.And(
                    Builders<Invoice>.Filter.In(i => i.Id, ids),
                    Builders<Invoice>.Filter.Ne(i => i.Status, "VOIDED")))
                .Project(i => new { i.Id, i.OnlineFeeAmount, i.TotalNet })
                .ToListAsync())
            .ToDictionary(i => i.Id!, i => OnlineFeeRatio(i.OnlineFeeAmount, i.TotalNet));
    }

    /// <summary>
    /// Distinct count of <c>ClientId</c>s with at least one BOOKED or
    /// CHECKED_IN attendance in the trailing 30 days. Cancellations,
    /// late-cancels and no-shows are excluded so "active" reflects clients
    /// who actually engaged with the studio rather than ones who reserved
    /// and bailed.
    /// </summary>
    private async Task<int> CountActiveClientsAsync(DateTime sinceUtc)
    {
        var statuses = ActiveBookedStatuses;

        // We use Distinct over a server-side projection rather than pulling
        // the whole collection into memory. For a studio on the scale of
        // ~100-300 attendances/month, either pattern is fine; the projection
        // matters when traffic grows. Result is a single round-trip + a
        // distinct list of strings.
        var distinct = await _attendances.Distinct(
            a => a.ClientId,
            Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.Gte(a => a.BookedAt, sinceUtc),
                Builders<Attendance>.Filter.In(a => a.Status, statuses)))
            .ToListAsync();

        return distinct.Count;
    }

    /// <summary>
    /// Counts classes the studio actually <b>held with attendees</b> in the current
    /// Monday&ndash;Sunday window: <c>COMPLETED</c> <see cref="CalendarSession"/> rows
    /// that have at least one <c>CHECKED_IN</c> attendee. Scheduled-but-not-yet-held
    /// sessions, and empty sessions (no bookings or all no-shows), are excluded.
    /// </summary>
    private async Task<int> CountClassesThisWeekAsync(DateTime weekStartUtc, DateTime weekEndUtc)
    {
        var completedSessionIds = await _sessions
            .Find(Builders<CalendarSession>.Filter.And(
                Builders<CalendarSession>.Filter.Gte(s => s.StartTime, weekStartUtc),
                Builders<CalendarSession>.Filter.Lt(s => s.StartTime, weekEndUtc),
                Builders<CalendarSession>.Filter.Eq(s => s.Status, "COMPLETED")))
            .Project(s => s.Id)
            .ToListAsync();
        if (completedSessionIds.Count == 0) return 0;

        // Distinct completed sessions that had at least one checked-in attendee.
        var sessionsWithAttendees = await _attendances.Distinct(
            a => a.CalendarSessionId,
            Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.In(a => a.CalendarSessionId, completedSessionIds),
                Builders<Attendance>.Filter.In(a => a.Status, AttendedStatuses)))
            .ToListAsync();

        return sessionsWithAttendees.Count;
    }

    /// <summary>
    /// Sums <c>StaffPayable.TotalPayable + OwnerDistribution.TotalPayable</c>
    /// for the requested <paramref name="year"/> / <paramref name="month"/>.
    /// When neither collection has any rows for that month (no washout has
    /// been computed yet), falls back to the <strong>most recent prior
    /// month</strong> with data and flags the result so the dashboard can
    /// render a *"From {label} (current month not yet computed)"* subtitle.
    /// </summary>
    /// <returns>
    /// A 3-tuple of (sum, period-label, isLatestComputed). <c>isLatestComputed</c>
    /// is <c>true</c> only when the fallback path activated. When neither the
    /// current month nor any prior month has data, returns <c>(0, "", false)</c>
    /// and the dashboard handles that as the "no payroll yet computed" state.
    /// </returns>
    private async Task<(decimal vnd, string label, bool isLatestComputed)> ComputePayrollEstimateAsync(int year, int month)
    {
        // ── 1. Probe the requested month first ──────────────────────────
        var (currentSum, hasRows) = await SumPayrollAsync(year, month);
        if (hasRows)
        {
            return (currentSum, FormatPeriodLabel(year, month), false);
        }

        // ── 2. Fall back to the latest prior month with rows ────────────
        // We use the StaffPayable + OwnerDistribution collections because
        // those are the only two with payroll-relevant Year/Month tuples.
        // A union find is simpler and faster than scanning the whole table:
        // pick the lex-greatest (Year*12+Month) tuple that's strictly before
        // the requested period.
        var latest = await FindLatestPayrollPeriodAsync(year, month);
        if (latest is null)
        {
            return (0m, string.Empty, false);
        }

        var (latestSum, _) = await SumPayrollAsync(latest.Value.year, latest.Value.month);
        return (latestSum, FormatPeriodLabel(latest.Value.year, latest.Value.month), true);
    }

    /// <summary>
    /// Sum of all StaffPayable + OwnerDistribution TotalPayable values for the
    /// (year, month) tuple. Returns the sum and a flag indicating whether any
    /// row was found at all (so the caller can distinguish "computed but
    /// genuinely zero" from "no washout yet").
    /// </summary>
    private async Task<(decimal sum, bool hasRows)> SumPayrollAsync(int year, int month)
    {
        var staffTask = _staffPayables
            .Find(s => s.Year == year && s.Month == month)
            .ToListAsync();
        var ownerTask = _ownerDistributions
            .Find(d => d.Year == year && d.Month == month)
            .ToListAsync();
        await Task.WhenAll(staffTask, ownerTask);

        var staffSum = staffTask.Result.Sum(s => s.TotalPayable);
        var ownerSum = ownerTask.Result.Sum(d => d.TotalPayable);
        var hasRows = staffTask.Result.Count > 0 || ownerTask.Result.Count > 0;

        return (staffSum + ownerSum, hasRows);
    }

    /// <summary>
    /// Returns the (year, month) tuple of the latest payroll-bearing month
    /// strictly before the supplied (year, month). Looks at both collections
    /// and picks the most recent. <c>null</c> when neither collection has
    /// rows older than the supplied period.
    /// </summary>
    private async Task<(int year, int month)?> FindLatestPayrollPeriodAsync(int year, int month)
    {
        // We project Year + Month and sort descending in-memory rather than
        // relying on a compound sort, because the collections aren't huge and
        // this keeps the implementation independent of which compound index
        // happens to be present (those are owned by AccountingService).
        var staffPeriods = await _staffPayables
            .Find(Builders<StaffPayable>.Filter.Or(
                Builders<StaffPayable>.Filter.Lt(s => s.Year, year),
                Builders<StaffPayable>.Filter.And(
                    Builders<StaffPayable>.Filter.Eq(s => s.Year, year),
                    Builders<StaffPayable>.Filter.Lt(s => s.Month, month))))
            .Project(s => new { s.Year, s.Month })
            .ToListAsync();

        var ownerPeriods = await _ownerDistributions
            .Find(Builders<OwnerDistribution>.Filter.Or(
                Builders<OwnerDistribution>.Filter.Lt(d => d.Year, year),
                Builders<OwnerDistribution>.Filter.And(
                    Builders<OwnerDistribution>.Filter.Eq(d => d.Year, year),
                    Builders<OwnerDistribution>.Filter.Lt(d => d.Month, month))))
            .Project(d => new { d.Year, d.Month })
            .ToListAsync();

        var combined = staffPeriods
            .Select(p => (p.Year, p.Month))
            .Concat(ownerPeriods.Select(p => (p.Year, p.Month)))
            .ToList();

        if (combined.Count == 0) return null;

        // Sort descending by (year * 12 + month) so the most recent prior
        // month wins regardless of which collection it came from.
        return combined
            .OrderByDescending(p => p.Year * 12 + p.Month)
            .First();
    }

    /// <summary>
    /// Returns the UTC start-of-Monday for the ISO week containing <paramref name="utc"/>.
    /// We anchor on Monday because Vietnam &mdash; like the rest of ISO 8601 &mdash;
    /// treats Monday as the start of the week. Using <c>DayOfWeek.Sunday</c>
    /// (the .NET default) would split Vietnamese weekends across two reporting buckets.
    /// </summary>
    private static DateTime StartOfIsoWeek(DateTime utc)
    {
        // DayOfWeek: Sunday=0, Monday=1, …, Saturday=6.
        // Map to ISO: Monday=0, Tuesday=1, …, Sunday=6.
        var diff = ((int)utc.DayOfWeek + 6) % 7;
        var date = new DateTime(utc.Year, utc.Month, utc.Day, 0, 0, 0, DateTimeKind.Utc);
        return date.AddDays(-diff);
    }

    /// <summary>
    /// Renders <c>(2026, 5)</c> as <c>"May 2026"</c>. Uses invariant culture
    /// because the dashboard is English-only this slice; localisation lands
    /// in a future i18n slice.
    /// </summary>
    private static string FormatPeriodLabel(int year, int month)
    {
        var anchor = new DateTime(year, month, 1);
        return anchor.ToString("MMM yyyy", CultureInfo.InvariantCulture);
    }

    // ── P3-S03 ── Top Clients ────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<List<TopClientDto>> GetTopClientsAsync(AnalyticsRangeQuery range, int top = 10)
    {
        // Guard: spec says the controller validates, but a defensive `top <= 0`
        // check here keeps the service safely callable from tests / direct DI.
        if (top <= 0) return new List<TopClientDto>();

        var payments = await _payments
            .Find(Builders<Payment>.Filter.And(
                Builders<Payment>.Filter.Gte(p => p.PaymentDate, range.StartDate),
                Builders<Payment>.Filter.Lt(p => p.PaymentDate, range.EndDate)))
            .ToListAsync();

        var paidByInvoiceId = payments
            .Where(p => !string.IsNullOrWhiteSpace(p.InvoiceId))
            .GroupBy(p => p.InvoiceId!)
            .ToDictionary(g => g.Key, g => g.Sum(p => p.AmountPaid));

        if (paidByInvoiceId.Count == 0) return new List<TopClientDto>();

        var paidInvoices = await _invoices
            .Find(Builders<Invoice>.Filter.In(i => i.Id, paidByInvoiceId.Keys))
            .ToListAsync();

        // Net each invoice's collected amount of its online (Stripe) pass-through
        // fee before it counts as revenue — the fee is not studio earnings
        // (mirrors SumCollectedAsync). The gross paidByInvoiceId is still used for
        // the "paid anything at all?" presence checks below.
        var netPaidByInvoiceId = paidInvoices.ToDictionary(
            i => i.Id!,
            i => paidByInvoiceId.GetValueOrDefault(i.Id ?? string.Empty)
                 * (1m - OnlineFeeRatio(i.OnlineFeeAmount, i.TotalNet)));

        // Anonymous invoices contribute revenue to other surfaces (P2-S11 grid)
        // but Top Clients needs a human to rank — strip them here.
        var rankable = paidInvoices
            .Where(i => !IsAnonymousClient(i.ClientId))
            .Where(i => paidByInvoiceId.GetValueOrDefault(i.Id ?? string.Empty) > 0m)
            .ToList();

        if (rankable.Count == 0) return new List<TopClientDto>();

        // Resolve which ProductIds in the window are PACKAGE-typed. We need
        // this to stamp HasPackagePurchase. One round-trip for every product
        // referenced; cheaper than a `$lookup` per invoice and still fast at
        // studio scale (catalogue size O(50-100)).
        var distinctProductIds = rankable
            .SelectMany(i => i.Lines.Select(l => l.ProductId))
            .Where(pid => !string.IsNullOrEmpty(pid))
            .Distinct()
            .ToList();

        var packageProductIds = distinctProductIds.Count == 0
            ? new HashSet<string>()
            : (await _products
                .Find(Builders<Product>.Filter.And(
                    Builders<Product>.Filter.In(p => p.Id, distinctProductIds),
                    Builders<Product>.Filter.Eq(p => p.Type, "PACKAGE")))
                .Project(p => p.Id!)  // BaseEntity.Id is annotated nullable but Mongo always populates _id on read.
                .ToListAsync())
                .ToHashSet();

        // Group by client, summing TotalNet + InvoiceCount and stamping
        // HasPackagePurchase iff *any* line in any of that client's invoices
        // resolves to a PACKAGE product.
        var grouped = rankable
            .GroupBy(i => i.ClientId)
            .Select(g => new
            {
                ClientId = g.Key,
                RevenueVnd = g.Sum(i => netPaidByInvoiceId.GetValueOrDefault(i.Id ?? string.Empty)),
                InvoiceCount = g.Count(),
                FirstInvoiceDate = g.Min(i => i.IssueDate),
                LastInvoiceDate = g.Max(i => i.IssueDate),
                HasPackagePurchase = g.Any(i =>
                    i.Lines.Any(l => packageProductIds.Contains(l.ProductId))),
            })
            .OrderByDescending(x => x.RevenueVnd)
            .Take(top)
            .ToList();

        if (grouped.Count == 0) return new List<TopClientDto>();

        // Resolve client display names. One bulk fetch beats N individual
        // FindOneByIdAsync calls. Missing clients (deleted, GDPR-erased, etc.)
        // are surfaced with a placeholder name so the dashboard still ranks
        // them; the operator can decide whether to investigate.
        var clientIds = grouped.Select(g => g.ClientId).ToList();
        var clients = await _clients
            .Find(Builders<Client>.Filter.In(c => c.Id, clientIds))
            .Project(c => new { c.Id, c.FullName, c.CountryOfOrigin })
            .ToListAsync();
        var clientLookup = clients.ToDictionary(c => c.Id!, c => (c.FullName, c.CountryOfOrigin));  // _id always populated on read.

        return grouped.Select(g =>
        {
            var hasName = clientLookup.TryGetValue(g.ClientId, out var info);
            return new TopClientDto
            {
                ClientId = g.ClientId,
                FullName = hasName ? info.FullName : "(deleted client)",
                Country = hasName ? info.CountryOfOrigin : null,
                RevenueVnd = g.RevenueVnd,
                InvoiceCount = g.InvoiceCount,
                FirstInvoiceDate = g.FirstInvoiceDate,
                LastInvoiceDate = g.LastInvoiceDate,
                HasPackagePurchase = g.HasPackagePurchase,
            };
        }).ToList();
    }

    /// <summary>
    /// True when the supplied client id should be treated as anonymous /
    /// drop-in (excluded from Top Clients ranking). Covers the three shapes
    /// real-world data has produced: <c>null</c>, empty string, and the
    /// 24-zero ObjectId sentinel.
    /// </summary>
    private static bool IsAnonymousClient(string? clientId)
        => string.IsNullOrWhiteSpace(clientId) || clientId == EmptyObjectId;

    // ── P3-S03 ── Top Class Times ────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<List<TopClassTimeDto>> GetTopClassTimesAsync(AnalyticsRangeQuery range, string? format = null)
    {
        // 1. Pull sessions that started in window and weren't cancelled or blocked.
        // These define the universe of "classes held" — the denominator for
        // OccupancyPct and the bucket source for hour-of-day.
        var sessionFilters = new List<FilterDefinition<CalendarSession>>
        {
            Builders<CalendarSession>.Filter.Gte(s => s.StartTime, range.StartDate),
            Builders<CalendarSession>.Filter.Lt(s => s.StartTime, range.EndDate),
            // Only classes that actually happened form the occupancy denominator;
            // including future SCHEDULED sessions added empty capacity and
            // understated occupancy for any window containing upcoming dates.
            Builders<CalendarSession>.Filter.Eq(s => s.Status, "COMPLETED"),
        };
        if (!string.IsNullOrWhiteSpace(format))
        {
            // Allow caller to filter to GROUP / MAT / PRIVATE / DUO. Unknown values
            // pass through to Mongo and just yield no rows — acceptable since
            // the controller layer is the gatekeeper.
            sessionFilters.Add(Builders<CalendarSession>.Filter.Eq(s => s.Format, format));
        }

        var sessions = await _sessions
            .Find(Builders<CalendarSession>.Filter.And(sessionFilters))
            .ToListAsync();
        if (sessions.Count == 0) return new List<TopClassTimeDto>();

        var sessionIds = sessions.Select(s => s.Id).ToList();

        // 2. Pull attendances that link to those sessions and counted as a
        // booking (BOOKED) or a check-in (CHECKED_IN). Cancellations and
        // no-shows are excluded from BookingCount per the spec.
        var attendances = await _attendances
            .Find(Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.In(a => a.CalendarSessionId, sessionIds),
                Builders<Attendance>.Filter.In(a => a.Status, ActiveBookedStatuses)))
            .ToListAsync();

        // 3. Build the bucket map. Key = (HourOfDay UTC, Format).
        // We carry the session's Format on the bucket key so a 9am hour with
        // both GROUP and PRIVATE sessions surfaces as two rows, which is what
        // the bar chart wants. When `format` was already filtered server-side,
        // every bucket has the same Format anyway.
        var sessionLookup = sessions.ToDictionary(s => s.Id!, s => s);  // _id always populated on read.
        var buckets = new Dictionary<(int hour, string fmt), BucketAccumulator>();

        foreach (var session in sessions)
        {
            var key = (session.StartTime.Hour, session.Format);
            if (!buckets.TryGetValue(key, out var acc))
            {
                acc = new BucketAccumulator();
                buckets[key] = acc;
            }
            acc.SessionsHeld += 1;
            acc.CapacitySum += session.Capacity;
        }

        foreach (var attendance in attendances)
        {
            // Defensive: the attendance's session may have been filtered out
            // by the format filter — skip it if so rather than orphan-counting.
            if (attendance.CalendarSessionId is null) continue;
            if (!sessionLookup.TryGetValue(attendance.CalendarSessionId, out var session)) continue;

            var key = (session.StartTime.Hour, session.Format);
            if (!buckets.TryGetValue(key, out var acc)) continue;

            acc.BookingCount += 1;
            if (AttendedStatuses.Contains(attendance.Status)) acc.AttendedCount += 1;
        }

        // 4. Materialise to DTOs sorted by BookingCount desc, then hour asc
        // (so two equally-popular hours render in chronological order).
        return buckets
            .Select(kvp => new TopClassTimeDto
            {
                HourOfDay = kvp.Key.hour,
                Format = kvp.Key.fmt,
                BookingCount = kvp.Value.BookingCount,
                AttendedCount = kvp.Value.AttendedCount,
                SessionsHeld = kvp.Value.SessionsHeld,
                OccupancyPct = ComputeOccupancyPct(kvp.Value),
            })
            .OrderByDescending(b => b.BookingCount)
            .ThenBy(b => b.HourOfDay)
            .ToList();
    }

    /// <summary>
    /// Per-bucket running totals. Internal helper class — not exposed.
    /// </summary>
    private sealed class BucketAccumulator
    {
        public int BookingCount;
        public int AttendedCount;
        public int SessionsHeld;
        public int CapacitySum;
    }

    /// <summary>
    /// AttendedCount / (SessionsHeld * AvgCapacity) * 100, rounded to 1dp.
    /// Returns 0 when no sessions held (empty bucket can't yield a percentage).
    /// We use AvgCapacity rather than max-or-first so a bucket where one slot
    /// was a 12-cap reformer and another was a 10-cap mat doesn't get
    /// arithmetically punished.
    /// </summary>
    private static decimal ComputeOccupancyPct(BucketAccumulator acc)
    {
        if (acc.SessionsHeld == 0 || acc.CapacitySum == 0) return 0m;

        // CapacitySum is the sum across SessionsHeld sessions, so dividing
        // AttendedCount by CapacitySum yields the same answer as dividing by
        // (SessionsHeld * AvgCapacity) — with one fewer rounding step.
        var pct = (decimal)acc.AttendedCount / acc.CapacitySum * 100m;
        return Math.Round(pct, 1, MidpointRounding.AwayFromZero);
    }

    // ── P3-S04 ── Customer mix (recurring vs one-time vs dormant) ────────────

    /// <inheritdoc />
    public async Task<List<CustomerSegmentationDto>> GetCustomerSegmentationAsync(AnalyticsRangeQuery range)
    {
        // 1. Cohort window: trailing 90 days from range.EndDate.
        // Anchored on EndDate (not StartDate) per the spec — for a "March 2026"
        // view the segmentation reflects who's recurring as of end-of-March,
        // independent of how wide the surrounding revenue window is.
        var cohortEnd = range.EndDate;
        var cohortStart = cohortEnd.AddDays(-90);

        // 2. Pull attendances inside the cohort window. Excludes CANCELLED /
        // NO_SHOW / LATE_CANCEL — those don't represent the kind of client
        // engagement we're segmenting on. BookedAt is the canonical engagement
        // timestamp (matches GetDashboardKpisAsync's active-clients window).
        var cohortAttendances = await _attendances
            .Find(Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.Gte(a => a.BookedAt, cohortStart),
                Builders<Attendance>.Filter.Lt(a => a.BookedAt, cohortEnd),
                Builders<Attendance>.Filter.In(a => a.Status, ActiveBookedStatuses)))
            .Project(a => new { a.ClientId, a.BookedAt })
            .ToListAsync();

        // 3. Group by client → count attendances. Drop anonymous rows (no
        // client to bucket). At studio scale this is ~hundreds of attendances;
        // C#-side grouping is faster than a Mongo $group + roundtrip.
        var attendanceByClient = cohortAttendances
            .Where(a => !IsAnonymousClient(a.ClientId))
            .GroupBy(a => a.ClientId!)
            .ToDictionary(g => g.Key, g => g.Count());

        // 4. Bucket clients into RECURRING / ONE_TIME based on count.
        var recurringIds = attendanceByClient
            .Where(kv => kv.Value >= 2)
            .Select(kv => kv.Key)
            .ToHashSet();
        var oneTimeIds = attendanceByClient
            .Where(kv => kv.Value == 1)
            .Select(kv => kv.Key)
            .ToHashSet();

        // 5. DORMANT cross-check. A dormant client has zero cohort-window
        // attendances but ≥ 1 historical attendance ever. Strategy:
        //   a. Pull every distinct ClientId that's ever generated an
        //      attendance row (excluding anonymous rows).
        //   b. Subtract recurring + one-time → remainder = dormant candidates.
        //   c. Intersect with currently-active Client documents so soft-deleted
        //      clients don't pad the dormant count with ghosts.
        var allEverAttendedIds = (await _attendances
            .Distinct(a => a.ClientId, Builders<Attendance>.Filter.Empty)
            .ToListAsync())
            .Where(id => !IsAnonymousClient(id))
            .Where(id => id != null)
            .Select(id => id!)
            .ToHashSet();

        var dormantCandidates = allEverAttendedIds
            .Except(recurringIds)
            .Except(oneTimeIds)
            .ToList();

        var activeDormantIds = dormantCandidates.Count == 0
            ? new HashSet<string>()
            : (await _clients
                // Existence check only. Client / BaseEntity carry no IsActive
                // / soft-delete column at this point in Phase 3, so a candidate
                // surviving this filter just means "still has a Client document"
                // — a hard-deleted (GDPR-erased) client drops out cleanly.
                // Add an `IsActive` clause here if/when the schema gains one.
                .Find(Builders<Client>.Filter.In(c => c.Id, dormantCandidates))
                .Project(c => c.Id!)
                .ToListAsync())
                .ToHashSet();

        // 6. Per-segment revenue. Pull every PAID invoice in the supplied
        // range once and bucket the totals C#-side; cheaper than three
        // separate $lookup-per-segment queries.
        var rangePayments = await _payments
            .Find(Builders<Payment>.Filter.And(
                Builders<Payment>.Filter.Gte(p => p.PaymentDate, range.StartDate),
                Builders<Payment>.Filter.Lt(p => p.PaymentDate, range.EndDate)))
            .ToListAsync();

        var paidByInvoiceId = rangePayments
            .Where(p => !string.IsNullOrWhiteSpace(p.InvoiceId))
            .GroupBy(p => p.InvoiceId!)
            .ToDictionary(g => g.Key, g => g.Sum(p => p.AmountPaid));

        // Each invoice's collected amount, netted of its online (Stripe)
        // pass-through fee — the fee is not studio revenue (mirrors
        // SumCollectedAsync).
        var rangeInvoices = paidByInvoiceId.Count == 0
            ? new List<(string? ClientId, decimal Revenue)>()
            : (await _invoices
                .Find(Builders<Invoice>.Filter.In(i => i.Id, paidByInvoiceId.Keys))
                .Project(i => new { i.Id, i.ClientId, i.OnlineFeeAmount, i.TotalNet })
                .ToListAsync())
                .Select(i => (
                    ClientId: i.ClientId,
                    Revenue: paidByInvoiceId.GetValueOrDefault(i.Id ?? string.Empty)
                             * (1m - OnlineFeeRatio(i.OnlineFeeAmount, i.TotalNet))))
                .ToList();

        decimal recurringRevenue = 0m;
        decimal oneTimeRevenue = 0m;
        decimal dormantRevenue = 0m;
        foreach (var inv in rangeInvoices)
        {
            if (IsAnonymousClient(inv.ClientId)) continue;
            if (recurringIds.Contains(inv.ClientId!)) recurringRevenue += inv.Revenue;
            else if (oneTimeIds.Contains(inv.ClientId!)) oneTimeRevenue += inv.Revenue;
            else if (activeDormantIds.Contains(inv.ClientId!)) dormantRevenue += inv.Revenue;
            // Otherwise the invoice belongs to a client with no historical
            // attendance at all — they're outside the segmentation universe
            // (typically a brand-new client whose first attendance hasn't been
            // recorded yet). We drop them silently rather than introduce a
            // fourth "Unsegmented" row that'd just confuse the operator.
        }

        // 7. RevenueShare math. Q3-S04-2 = (A): denominator excludes DORMANT.
        // The headline ratio is a binary recurring-vs-one-time read; dormant
        // contributes a footnote. Avoids divide-by-zero when both buckets
        // are empty (segment-share = 0 in that case is the honest answer).
        var binaryRevenue = recurringRevenue + oneTimeRevenue;
        decimal Share(decimal segmentRevenue) =>
            binaryRevenue == 0m
                ? 0m
                : Math.Round(segmentRevenue / binaryRevenue, 4);

        return new List<CustomerSegmentationDto>
        {
            new()
            {
                Segment = "RECURRING",
                ClientCount = recurringIds.Count,
                RevenueVnd = recurringRevenue,
                RevenueShare = Share(recurringRevenue),
                AttendanceCount = recurringIds.Sum(id => attendanceByClient[id]),
            },
            new()
            {
                Segment = "ONE_TIME",
                ClientCount = oneTimeIds.Count,
                RevenueVnd = oneTimeRevenue,
                RevenueShare = Share(oneTimeRevenue),
                AttendanceCount = oneTimeIds.Count,  // by definition = 1 each
            },
            new()
            {
                Segment = "DORMANT",
                ClientCount = activeDormantIds.Count,
                RevenueVnd = dormantRevenue,
                // DORMANT is excluded from the denominator. Its share is
                // intentionally surfaced as 0; the dashboard treats it as a
                // footnote, not a chart slice.
                RevenueShare = 0m,
                AttendanceCount = 0,  // by definition — no in-window engagement
            },
        };
    }

    // ── P3-S05 ── Country distribution (all-time snapshot, no date window) ─

    private const string UnknownCountrySentinel = "Unknown";

    /// <inheritdoc />
    public async Task<List<CountryDistributionDto>> GetCountryDistributionAsync()
    {
        // 1. Pull every client's country-of-origin. Projection keeps the read
        // light — we don't need any other field. At studio scale this is a
        // few hundred rows; running this through a Mongo `$group` pipeline
        // would be overkill and would also force us to encode the
        // null/empty/whitespace → "Unknown" rollup as a `$cond` / `$ifNull`
        // chain, which obscures the intent. C#-side grouping reads cleanly.
        var countries = await _clients
            .Find(Builders<Client>.Filter.Empty)
            .Project(c => c.CountryOfOrigin)
            .ToListAsync();

        if (countries.Count == 0) return new List<CountryDistributionDto>();

        // 2. Bucket by country. null / empty / whitespace all collapse to
        // the "Unknown" sentinel — operators want a single row to scan, not
        // three different flavours of missing data.
        var grouped = countries
            .GroupBy(c => string.IsNullOrWhiteSpace(c) ? UnknownCountrySentinel : c!.Trim())
            .Select(g => new { Country = g.Key, Count = g.Count() })
            .ToList();

        var total = grouped.Sum(g => g.Count);
        if (total == 0) return new List<CountryDistributionDto>();

        // 3. Sort: descending by count, with "Unknown" pinned last regardless
        // of its count. The two-level sort keeps the operator's eye on real
        // countries first; an "Unknown" row that overshadows real data would
        // hint at a data-quality problem the operator already knows about.
        // Tie-break by country name ascending so the order is deterministic
        // across runs (matters for snapshot tests + UX consistency).
        var ordered = grouped
            .OrderBy(g => g.Country == UnknownCountrySentinel ? 1 : 0)
            .ThenByDescending(g => g.Count)
            .ThenBy(g => g.Country, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // 4. Project to DTOs with shares. Share precision matches P3-S04
        // (4 d.p.) so the frontend percent column is consistent across cards.
        return ordered.Select(g => new CountryDistributionDto
        {
            Country = g.Country,
            ClientCount = g.Count,
            Share = Math.Round((decimal)g.Count / total, 4),
        }).ToList();
    }

    // ── P3-S06a ── Attendance health rates ────────────────────────────────

    private static readonly HashSet<string> _validGroupBy =
        new(StringComparer.OrdinalIgnoreCase) { "instructor", "blueprint", "timeSlot" };

    /// <inheritdoc />
    public async Task<List<AttendanceRateDto>> GetAttendanceRatesAsync(
        AnalyticsRangeQuery range, string groupBy)
    {
        if (range == null) throw new ArgumentNullException(nameof(range));
        if (string.IsNullOrWhiteSpace(groupBy) || !_validGroupBy.Contains(groupBy))
        {
            // Defensive — controller already validates, but a service-level
            // guard means a future internal caller can't get a misleading
            // empty result by passing garbage.
            throw new ArgumentException(
                $"groupBy must be one of: instructor, blueprint, timeSlot. Got: '{groupBy}'.",
                nameof(groupBy));
        }

        // 1. Pull completed sessions in the window. The denominator policy
        // (Q3-S06a-1 = A) is "only sessions the studio held" — sessions
        // cancelled by the studio shouldn't drag down the instructor's
        // no-show rate. We project just the fields we need to keep the
        // read light.
        var sessions = await _sessions
            .Find(s =>
                s.StartTime >= range.StartDate &&
                s.StartTime < range.EndDate &&
                s.Status == "COMPLETED")
            .Project(s => new
            {
                s.Id,
                s.InstructorId,
                s.InstructorName,
                s.ClassBlueprintId,
                s.ClassName,
                s.StartTime,
            })
            .ToListAsync();

        if (sessions.Count == 0) return new List<AttendanceRateDto>();

        // Lookup table keyed by session id — every grouping needs to look
        // up session metadata for each attendance, and a dictionary keeps
        // the inner loop O(1) instead of O(n).
        var sessionsById = sessions.ToDictionary(s => s.Id!, s => s);
        var sessionIds = sessionsById.Keys.ToList();

        // 2. Pull attendances against those sessions. Excludes RESERVED (never
        // confirmed intent) and RESCHEDULED (the booking — its seat and payment —
        // was moved to another session, so the moved-away original must not count
        // against this session's rates or it inflates the denominator). The
        // remaining statuses (BOOKED / CHECKED_IN / ARRIVED / NO_SHOW /
        // LATE_CANCEL / CANCELLED) each represent a confirmed booking that
        // resolved one way or another.
        var attendances = await _attendances
            .Find(Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.In(a => a.CalendarSessionId, sessionIds),
                Builders<Attendance>.Filter.Ne(a => a.Status, "RESERVED"),
                Builders<Attendance>.Filter.Ne(a => a.Status, "RESCHEDULED")))
            .Project(a => new { a.CalendarSessionId, a.Status })
            .ToListAsync();

        if (attendances.Count == 0)
        {
            // Sessions held but nobody booked — represent as one row per
            // group with zero rates so the operator sees "we ran X sessions
            // but had no attendance" rather than a confusing empty card.
            return BuildEmptyAttendanceRows(sessions, groupBy);
        }

        // 3. Group on the requested dimension. The grouper produces both
        // the stable key and the display label in one place so the three
        // groupBy variants share the same downstream rollup logic. Local
        // static func avoids C# 10 lambda return-type inference issues
        // with switch expressions on tuple types.
        var lower = groupBy.ToLowerInvariant();
        (string key, string label) Group(string sid)
        {
            var s = sessionsById[sid];
            switch (lower)
            {
                case "instructor":
                    return (s.InstructorId ?? string.Empty,
                        string.IsNullOrWhiteSpace(s.InstructorName) ? "(unassigned)" : s.InstructorName);
                case "blueprint":
                    return (s.ClassBlueprintId ?? string.Empty,
                        string.IsNullOrWhiteSpace(s.ClassName) ? "(unnamed class)" : s.ClassName);
                case "timeslot":
                    // UTC HH bucket — folds into the existing _studioTz
                    // follow-up; do NOT silently translate to studio-local
                    // here without consensus on a global TZ constant first.
                    var hh = s.StartTime.ToUniversalTime().Hour.ToString("D2");
                    return (hh, $"{hh}:00");
                default:
                    throw new InvalidOperationException($"unreachable groupBy: {lower}");
            }
        }

        // 4. Walk each attendance, attribute it to a (key, label) bucket.
        // We track session-ids per-bucket as a HashSet so CompletedSessions
        // counts unique sessions held for the group, not "attendance rows
        // referencing a session" (which would over-count for popular slots).
        var buckets = new Dictionary<string, AttendanceRateAccumulator>(StringComparer.Ordinal);
        foreach (var att in attendances)
        {
            if (string.IsNullOrEmpty(att.CalendarSessionId)) continue;
            if (!sessionsById.ContainsKey(att.CalendarSessionId)) continue;

            var (key, label) = Group(att.CalendarSessionId);
            if (!buckets.TryGetValue(key, out var acc))
            {
                acc = new AttendanceRateAccumulator { Key = key, Label = label };
                buckets[key] = acc;
            }
            acc.SessionIds.Add(att.CalendarSessionId);
            acc.AttendanceCount++;
            if (att.Status == "NO_SHOW") acc.NoShowCount++;
            else if (att.Status == "LATE_CANCEL") acc.LateCancelCount++;
        }

        // Also surface groups where sessions were held but nobody booked —
        // they're meaningful zero-rate rows the operator should see.
        foreach (var s in sessions)
        {
            var (key, label) = Group(s.Id!);
            if (!buckets.TryGetValue(key, out var acc))
            {
                acc = new AttendanceRateAccumulator { Key = key, Label = label };
                buckets[key] = acc;
            }
            acc.SessionIds.Add(s.Id!);
        }

        // 5. Project to DTOs. Sort: descending by no-show rate, tied buckets
        // resolved by descending attendance count so high-traffic groups
        // beat low-traffic ones at the same rate.
        return buckets.Values
            .Select(b => new AttendanceRateDto
            {
                GroupKey = b.Key,
                GroupLabel = b.Label,
                CompletedSessions = b.SessionIds.Count,
                AttendanceCount = b.AttendanceCount,
                NoShowCount = b.NoShowCount,
                LateCancelCount = b.LateCancelCount,
                NoShowRate = b.AttendanceCount == 0
                    ? 0m
                    : Math.Round((decimal)b.NoShowCount / b.AttendanceCount, 4),
                LateCancelRate = b.AttendanceCount == 0
                    ? 0m
                    : Math.Round((decimal)b.LateCancelCount / b.AttendanceCount, 4),
            })
            .OrderByDescending(r => r.NoShowRate)
            .ThenByDescending(r => r.AttendanceCount)
            .ThenBy(r => r.GroupLabel, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Builds zero-attendance rows when the window had completed sessions
    /// but no booked attendances. Each group gets a single row with
    /// CompletedSessions populated and all rate fields = 0.
    /// </summary>
    private static List<AttendanceRateDto> BuildEmptyAttendanceRows<TSession>(
        IEnumerable<TSession> sessions, string groupBy)
        where TSession : class
    {
        // Reuses the same grouping logic by funnelling through a small
        // local lambda. Kept private + nested-generic so the closure
        // captures the dynamic anonymous-type fields cleanly.
        var dict = new Dictionary<string, AttendanceRateDto>(StringComparer.Ordinal);
        foreach (dynamic s in sessions)
        {
            string key, label;
            switch (groupBy.ToLowerInvariant())
            {
                case "instructor":
                    key = (string)(s.InstructorId ?? string.Empty);
                    label = string.IsNullOrWhiteSpace((string)s.InstructorName) ? "(unassigned)" : (string)s.InstructorName;
                    break;
                case "blueprint":
                    key = (string)(s.ClassBlueprintId ?? string.Empty);
                    label = string.IsNullOrWhiteSpace((string)s.ClassName) ? "(unnamed class)" : (string)s.ClassName;
                    break;
                default: // timeSlot
                    var h = ((DateTime)s.StartTime).ToUniversalTime().Hour.ToString("D2");
                    key = h;
                    label = $"{h}:00";
                    break;
            }
            if (!dict.TryGetValue(key, out var row))
            {
                row = new AttendanceRateDto { GroupKey = key, GroupLabel = label };
                dict[key] = row;
            }
            row.CompletedSessions++;
        }
        return dict.Values
            .OrderBy(r => r.GroupLabel, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Mutable accumulator used during the group-and-rollup pass.</summary>
    private sealed class AttendanceRateAccumulator
    {
        public string Key { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public HashSet<string> SessionIds { get; } = new(StringComparer.Ordinal);
        public int AttendanceCount { get; set; }
        public int NoShowCount { get; set; }
        public int LateCancelCount { get; set; }
    }

    // ── P3-S06b ── Occupancy + booking-lead-time ───────────────────────

    /// <inheritdoc />
    public async Task<List<OccupancyDto>> GetOccupancyAsync(AnalyticsRangeQuery range)
    {
        if (range == null) throw new ArgumentNullException(nameof(range));

        // Stage 1: completed GROUP sessions in window. Format scope is the
        // critical filter — Private/Duo occupancy is degenerate (1-on-1
        // sessions are always 0% or 100%) and the §15.2 SOW row title is
        // literally "Avg Group Class Occupancy". Project only what we
        // need so the read stays cheap.
        var sessions = await _sessions
            .Find(s =>
                s.StartTime >= range.StartDate &&
                s.StartTime < range.EndDate &&
                s.Status == "COMPLETED" &&
                s.Format == "GROUP")
            .Project(s => new
            {
                s.Id,
                s.ClassBlueprintId,
                s.ClassName,
                s.Capacity,
            })
            .ToListAsync();

        if (sessions.Count == 0) return new List<OccupancyDto>();

        var sessionIds = sessions.Select(s => s.Id!).ToList();

        // Stage 2: attendances against those sessions, restricted to the
        // statuses that count toward our two numerators. We pull both
        // BOOKED and CHECKED_IN in one query so the per-attendance loop
        // can attribute each to the correct counter without a second
        // round-trip.
        var attendances = await _attendances
            .Find(Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.In(a => a.CalendarSessionId, sessionIds),
                Builders<Attendance>.Filter.In(a => a.Status, ActiveBookedStatuses)))
            .Project(a => new { a.CalendarSessionId, a.Status })
            .ToListAsync();

        // Stage 3: per-blueprint rollup. Capacity comes from the session
        // pass (one entry per session), counts come from the attendance
        // pass (one entry per attendance). Two passes rather than a
        // grouped LINQ join because Capacity is a session attribute, not
        // an attendance attribute, and we want to count distinct sessions.
        var buckets = new Dictionary<string, OccupancyAccumulator>(StringComparer.Ordinal);

        foreach (var s in sessions)
        {
            var key = s.ClassBlueprintId ?? string.Empty;
            if (!buckets.TryGetValue(key, out var acc))
            {
                acc = new OccupancyAccumulator
                {
                    BlueprintId = key,
                    BlueprintName = string.IsNullOrWhiteSpace(s.ClassName) ? "(unnamed class)" : s.ClassName,
                };
                buckets[key] = acc;
            }
            acc.SessionsHeld++;
            acc.TotalCapacity += s.Capacity;
            acc.SessionIds.Add(s.Id!);
        }

        // Map session-id → blueprint key so the attendance pass can
        // attribute each row in O(1). Built off the session pass so we
        // never miss a session that had zero attendances (common at
        // empty studio hours).
        var sessionToBlueprint = sessions.ToDictionary(s => s.Id!, s => s.ClassBlueprintId ?? string.Empty);

        foreach (var a in attendances)
        {
            if (string.IsNullOrEmpty(a.CalendarSessionId)) continue;
            if (!sessionToBlueprint.TryGetValue(a.CalendarSessionId, out var key)) continue;
            if (!buckets.TryGetValue(key, out var acc)) continue;

            acc.BookedCount++; // BOOKED + CHECKED_IN both count as "confirmed seat"
            if (AttendedStatuses.Contains(a.Status)) acc.CheckedInCount++;
        }

        // Stage 4: project to DTOs with both rates. Rounded to 4dp to
        // match the AttendanceRates / CountryDistribution precision.
        return buckets.Values
            .Select(b => new OccupancyDto
            {
                BlueprintId = b.BlueprintId,
                BlueprintName = b.BlueprintName,
                SessionsHeld = b.SessionsHeld,
                TotalCapacity = b.TotalCapacity,
                CheckedInCount = b.CheckedInCount,
                BookedCount = b.BookedCount,
                CapacityRate = b.TotalCapacity == 0
                    ? 0m
                    : Math.Round((decimal)b.CheckedInCount / b.TotalCapacity, 4),
                BookingFillRate = b.BookedCount == 0
                    ? 0m
                    : Math.Round((decimal)b.CheckedInCount / b.BookedCount, 4),
            })
            .OrderByDescending(r => r.CapacityRate)
            .ThenByDescending(r => r.SessionsHeld)
            .ThenBy(r => r.BlueprintName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <inheritdoc />
    public async Task<List<BookingLeadTimeDto>> GetBookingLeadTimeAsync(AnalyticsRangeQuery range)
    {
        if (range == null) throw new ArgumentNullException(nameof(range));

        // Stage 1: every session that started in the window, regardless
        // of Format or Status. Lead-time is a booking-behaviour metric,
        // not an attendance-quality one — we DO want to know how far
        // ahead clients booked even for sessions that ultimately
        // cancelled or had no-shows. Lead time is calculated against
        // session.StartTime, which is always set, so we project that.
        var sessions = await _sessions
            .Find(s =>
                s.StartTime >= range.StartDate &&
                s.StartTime < range.EndDate)
            .Project(s => new { s.Id, s.StartTime })
            .ToListAsync();

        // Build the empty-rows scaffold first — we always return five
        // rows, even when the window is empty. This keeps the histogram
        // X-axis stable across windows so the operator can compare
        // shapes month-over-month without the bars shifting.
        if (sessions.Count == 0) return BuildEmptyLeadTimeRows();

        var startById = sessions.ToDictionary(s => s.Id!, s => s.StartTime);
        var sessionIds = startById.Keys.ToList();

        // Stage 2: attendances against those sessions, restricted to the
        // statuses that constitute "actual bookings" per Q3-S06b-3 = (B).
        // CANCELLED is excluded — the spreadsheet rolls up real
        // attendances, not intentions. Project BookedAt for the lead
        // calculation; we don't need anything else.
        var attendances = await _attendances
            .Find(Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.In(a => a.CalendarSessionId, sessionIds),
                Builders<Attendance>.Filter.In(a => a.Status, ActiveBookedStatuses)))
            .Project(a => new { a.CalendarSessionId, a.BookedAt })
            .ToListAsync();

        if (attendances.Count == 0) return BuildEmptyLeadTimeRows();

        // Stage 3: bucket each attendance. The classifier helper centralises
        // the bucket boundaries so a future tweak (e.g. splitting 15+ into
        // 15-30 / 30+) only touches one place.
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var k in BookingLeadTimeBuckets.OrderedKeys) counts[k] = 0;

        var total = 0;
        foreach (var a in attendances)
        {
            if (string.IsNullOrEmpty(a.CalendarSessionId)) continue;
            if (!startById.TryGetValue(a.CalendarSessionId, out var sessionStart)) continue;

            var lead = (sessionStart - a.BookedAt).TotalDays;
            var key = BookingLeadTimeBuckets.ClassifyDays(lead);
            counts[key]++;
            total++;
        }

        // Stage 4: project to DTOs in the canonical order. Share rounded
        // to 4dp — the frontend formats as "%XX.X" so 4dp is plenty.
        return BookingLeadTimeBuckets.OrderedKeys
            .Select(k => new BookingLeadTimeDto
            {
                BucketKey = k,
                BucketLabel = BookingLeadTimeBuckets.LabelFor(k),
                BookingCount = counts[k],
                Share = total == 0 ? 0m : Math.Round((decimal)counts[k] / total, 4),
            })
            .ToList();
    }

    /// <summary>
    /// Returns five zero-count rows in canonical order. Used when the
    /// window has no qualifying sessions or attendances — the operator
    /// still gets a five-bar histogram so the X-axis layout is stable
    /// across months.
    /// </summary>
    private static List<BookingLeadTimeDto> BuildEmptyLeadTimeRows() =>
        BookingLeadTimeBuckets.OrderedKeys
            .Select(k => new BookingLeadTimeDto
            {
                BucketKey = k,
                BucketLabel = BookingLeadTimeBuckets.LabelFor(k),
                BookingCount = 0,
                Share = 0m,
            })
            .ToList();

    /// <summary>Mutable accumulator used during the occupancy rollup pass.</summary>
    private sealed class OccupancyAccumulator
    {
        public string BlueprintId { get; set; } = string.Empty;
        public string BlueprintName { get; set; } = string.Empty;
        public HashSet<string> SessionIds { get; } = new(StringComparer.Ordinal);
        public int SessionsHeld { get; set; }
        public int TotalCapacity { get; set; }
        public int CheckedInCount { get; set; }
        public int BookedCount { get; set; }
    }

    // ── P4-S08 ── Cohort retention ──────────────────────────────────────────

    /// <summary>
    /// Months-elapsed delta between two UTC year-month tuples. Used to compute
    /// both the cohort offset for an activity month and the "are we past this
    /// cell yet?" check for the future-sentinel value.
    /// </summary>
    private static int MonthDelta(int fromYear, int fromMonth, int toYear, int toMonth)
        => (toYear - fromYear) * 12 + (toMonth - fromMonth);

    /// <summary>UTC start-of-month for the supplied instant.</summary>
    private static DateTime StartOfMonthUtc(DateTime d)
        => new DateTime(d.Year, d.Month, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <inheritdoc />
    public async Task<List<CohortRetentionDto>> GetCohortRetentionAsync(int cohorts = 12)
    {
        if (cohorts < 1) cohorts = 1;
        if (cohorts > 24) cohorts = 24;

        // Anchor: start of *current* month UTC. The newest cohort row is this
        // month; rows extend back `cohorts - 1` months.
        var now = DateTime.UtcNow;
        var thisMonthStart = StartOfMonthUtc(now);
        var oldestCohortStart = thisMonthStart.AddMonths(-(cohorts - 1));
        // Activity horizon ends at start of NEXT month — the current month's
        // partial activity does count toward M0 (etc.) for cohorts old enough.
        var activityEnd = thisMonthStart.AddMonths(1);

        // 1. Pull every BOOKED / CHECKED_IN attendance whose BookedAt is in
        // [oldestCohortStart, activityEnd). Anything older can't influence
        // any cohort in the window AND can't contribute to a cell either —
        // safe to drop at the Mongo layer.
        //
        // We deliberately do NOT use a $group pipeline; the data set is
        // small (~6k rows for a typical studio-year) and the C# rollup is
        // dramatically easier to test and reason about.
        var attendances = await _attendances
            .Find(Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.Gte(a => a.BookedAt, oldestCohortStart),
                Builders<Attendance>.Filter.Lt(a => a.BookedAt, activityEnd),
                Builders<Attendance>.Filter.In(a => a.Status, ActiveBookedStatuses)))
            .Project(a => new { a.ClientId, a.BookedAt })
            .ToListAsync();

        // 2. Pull Clients created in the same window — needed for the Q1
        // "registered-but-never-attended" fallback. We project only the
        // fields we need.
        var clients = await _clients
            .Find(Builders<Client>.Filter.And(
                Builders<Client>.Filter.Gte(c => c.CreatedAt, oldestCohortStart),
                Builders<Client>.Filter.Lt(c => c.CreatedAt, activityEnd)))
            .Project(c => new { c.Id, c.CreatedAt })
            .ToListAsync();

        // 3. Derive each client's cohort month.
        //    First pass: every client with attendances in window — cohort =
        //    year-month of MIN(BookedAt).
        var firstAttendanceByClient = attendances
            .Where(a => !IsAnonymousClient(a.ClientId))
            .GroupBy(a => a.ClientId!)
            .ToDictionary(g => g.Key, g => g.Min(a => a.BookedAt));

        var cohortByClient = new Dictionary<string, (int year, int month)>(StringComparer.Ordinal);
        foreach (var (clientId, firstBooked) in firstAttendanceByClient)
        {
            cohortByClient[clientId] = (firstBooked.Year, firstBooked.Month);
        }

        // 4. Fallback pass — clients with no attendances in window but who
        // were created in window. Cohort = year-month of CreatedAt. Skips
        // clients whose CreatedAt predates the window AND have no
        // attendances in it (they're outside the universe for this report).
        foreach (var c in clients)
        {
            if (c.Id is null) continue;
            if (cohortByClient.ContainsKey(c.Id)) continue;  // first-attendance wins.
            cohortByClient[c.Id] = (c.CreatedAt.Year, c.CreatedAt.Month);
        }

        // 5. Cohort-row scaffold. Always returns exactly `cohorts` rows so
        // the heatmap stays a stable rectangle even when older months are
        // empty.
        var rows = new List<CohortRetentionDto>(cohorts);
        for (var i = 0; i < cohorts; i++)
        {
            var c = oldestCohortStart.AddMonths(i);
            rows.Add(new CohortRetentionDto
            {
                CohortMonth = $"{c.Year:D4}-{c.Month:D2}",
                CohortLabel = c.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                CohortSize = 0,
                Cells = new List<CohortRetentionCellDto>(cohorts),
            });
        }
        // Position-index of a (year,month) tuple in the rows[] array, or -1
        // when out-of-window.
        int IndexOf(int year, int month)
        {
            var delta = MonthDelta(oldestCohortStart.Year, oldestCohortStart.Month, year, month);
            return delta >= 0 && delta < cohorts ? delta : -1;
        }

        // 6. Populate cohort sizes + per-cell active-client sets. Cells are
        // accumulated into a HashSet<string> per (rowIdx, offset) so the
        // same client booking 5 times in March doesn't get over-counted —
        // each cell measures *distinct* active clients.
        var activeByCell = new Dictionary<(int rowIdx, int offset), HashSet<string>>();
        foreach (var (clientId, cohort) in cohortByClient)
        {
            var rowIdx = IndexOf(cohort.year, cohort.month);
            if (rowIdx < 0) continue;  // cohort fell outside window (defensive)
            rows[rowIdx].CohortSize++;
        }

        foreach (var a in attendances)
        {
            if (string.IsNullOrEmpty(a.ClientId)) continue;
            if (!cohortByClient.TryGetValue(a.ClientId!, out var cohort)) continue;
            var rowIdx = IndexOf(cohort.year, cohort.month);
            if (rowIdx < 0) continue;

            var offset = MonthDelta(cohort.year, cohort.month, a.BookedAt.Year, a.BookedAt.Month);
            if (offset < 0 || offset >= cohorts) continue;  // out-of-window cell

            var key = (rowIdx, offset);
            if (!activeByCell.TryGetValue(key, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                activeByCell[key] = set;
            }
            set.Add(a.ClientId!);
        }

        // 7. Materialise each row's `Cells` array — exactly `cohorts` cells,
        // future cells flagged with the -1 sentinel.
        for (var rowIdx = 0; rowIdx < cohorts; rowIdx++)
        {
            var cohortStart = oldestCohortStart.AddMonths(rowIdx);
            // monthsElapsed = how many full M-offsets are completable for
            // this cohort. Cohort born `thisMonthStart` has only M0 in
            // play; cohort born `oldestCohortStart` has M0..M{cohorts-1}.
            var monthsElapsed = MonthDelta(cohortStart.Year, cohortStart.Month, thisMonthStart.Year, thisMonthStart.Month);
            var row = rows[rowIdx];

            for (var offset = 0; offset < cohorts; offset++)
            {
                int active = 0;
                if (activeByCell.TryGetValue((rowIdx, offset), out var set))
                {
                    active = set.Count;
                }

                decimal pct;
                if (offset > monthsElapsed)
                {
                    // Future cell — not yet observable. Sentinel: -1.
                    pct = -1m;
                    active = 0;
                }
                else if (row.CohortSize == 0)
                {
                    // Empty cohort row — pct is meaningless. Use 0% (not -1)
                    // so the UI still renders the cell as "0%" / empty, not
                    // "muted dash". A row of zeros communicates "no clients
                    // joined this month".
                    pct = 0m;
                }
                else
                {
                    pct = Math.Round((decimal)active / row.CohortSize * 100m, 1, MidpointRounding.AwayFromZero);
                }

                row.Cells.Add(new CohortRetentionCellDto
                {
                    MonthOffset = offset,
                    ActiveClients = active,
                    RetentionPct = pct,
                });
            }
        }

        return rows;
    }

    // ── P6: Extended Analytics (CSV Sheet Parity + Industry Standard) ────────

    /// <inheritdoc />
    public async Task<MonthSummaryKpisDto> GetMonthSummaryAsync(AnalyticsRangeQuery range)
    {
        if (range == null) throw new ArgumentNullException(nameof(range));

        // 1. Revenue by product type, recognised from actual payments in the window.
        var payments = await _payments
            .Find(Builders<Payment>.Filter.And(
                Builders<Payment>.Filter.Gte(p => p.PaymentDate, range.StartDate),
                Builders<Payment>.Filter.Lt(p => p.PaymentDate, range.EndDate)))
            .ToListAsync();

        var paidByInvoiceId = payments
            .Where(p => !string.IsNullOrWhiteSpace(p.InvoiceId))
            .GroupBy(p => p.InvoiceId)
            .ToDictionary(g => g.Key, g => g.Sum(p => p.AmountPaid));

        var invoiceIds = paidByInvoiceId.Keys.ToList();
        var paidInvoices = invoiceIds.Count == 0
            ? new List<Invoice>()
            : await _invoices.Find(Builders<Invoice>.Filter.In(i => i.Id, invoiceIds)).ToListAsync();

        var distinctProductIds = paidInvoices
            .SelectMany(i => i.Lines.Select(l => l.ProductId))
            .Where(pid => !string.IsNullOrEmpty(pid))
            .Distinct()
            .ToList();

        var productsById = distinctProductIds.Count == 0
            ? new Dictionary<string, Product>()
            : (await _products
                .Find(Builders<Product>.Filter.In(p => p.Id, distinctProductIds))
                .ToListAsync())
                .Where(p => p.Id != null)
                .ToDictionary(p => p.Id!, p => p);

        decimal totalRevenue = 0m, singleClassRevenue = 0m, packageRevenue = 0m,
                merchandiseRevenue = 0m, rentalRevenue = 0m;

        foreach (var inv in paidInvoices)
        {
            var paidAmount = paidByInvoiceId.GetValueOrDefault(inv.Id ?? string.Empty);
            if (paidAmount <= 0m || inv.TotalNet <= 0m) continue;

            // Headline revenue excludes the online (Stripe) pass-through fee — it
            // is not studio earnings (mirrors SumCollectedAsync). The per-line
            // product buckets already exclude it (the fee lives on the invoice,
            // never inside a line), and the residual reconciliation below balances
            // the buckets against this now-net total. recognitionRatio stays on the
            // GROSS paid/TotalNet so partial-payment line recognition is unchanged.
            totalRevenue += paidAmount * (1m - OnlineFeeRatio(inv.OnlineFeeAmount, inv.TotalNet));
            var recognitionRatio = Math.Min(1m, paidAmount / inv.TotalNet);
            foreach (var line in inv.Lines)
            {
                var productType = line.ProductTypeSnapshot;
                if (string.IsNullOrEmpty(productType) && !string.IsNullOrEmpty(line.ProductId) && productsById.TryGetValue(line.ProductId, out var prod))
                    productType = prod.Type;

                var recognizedLineTotal = (line.LineTotal > 0m
                    ? line.LineTotal
                    : (line.UnitPrice * line.Quantity) - line.LineDiscount) * recognitionRatio;

                switch (productType)
                {
                    case "PACKAGE":
                        packageRevenue += recognizedLineTotal;
                        break;
                    case "MERCHANDISE":
                        merchandiseRevenue += recognizedLineTotal;
                        break;
                    case "FREELANCE_PACKAGE":
                    case "FREELANCE_SINGLE":
                        rentalRevenue += recognizedLineTotal;
                        break;
                    default:
                        // Check if line is tied to a session (class drop-in) or rental
                        if (!string.IsNullOrEmpty(line.CalendarSessionId))
                            singleClassRevenue += recognizedLineTotal;
                        else
                            singleClassRevenue += recognizedLineTotal; // Default bucket
                        break;
                }
            }
        }
        if (rentalRevenue <= 0m)
            rentalRevenue = Math.Max(0m, totalRevenue - singleClassRevenue - packageRevenue - merchandiseRevenue);
        if (rentalRevenue > 0) singleClassRevenue = totalRevenue - packageRevenue - merchandiseRevenue - rentalRevenue;

        // 2. Sessions actually HELD WITH ATTENDEES in the window: COMPLETED,
        //    non-freelance sessions that had at least one checked-in attendee.
        //    Scheduled (not yet held) and empty / all-no-show classes are excluded
        //    so class analytics reflect classes the studio actually taught.
        var completedSessions = await _sessions
            .Find(Builders<CalendarSession>.Filter.And(
                Builders<CalendarSession>.Filter.Gte(s => s.StartTime, range.StartDate),
                Builders<CalendarSession>.Filter.Lt(s => s.StartTime, range.EndDate),
                Builders<CalendarSession>.Filter.Eq(s => s.Status, "COMPLETED"),
                Builders<CalendarSession>.Filter.Eq(s => s.IsFreelance, false)))
            .ToListAsync();

        var completedSessionIds = completedSessions.Select(s => s.Id).ToList();
        var attendedSessionIds = completedSessionIds.Count == 0
            ? new HashSet<string?>()
            : (await _attendances.Distinct(
                    a => a.CalendarSessionId,
                    Builders<Attendance>.Filter.And(
                        Builders<Attendance>.Filter.In(a => a.CalendarSessionId, completedSessionIds),
                        Builders<Attendance>.Filter.In(a => a.Status, AttendedStatuses)))
                .ToListAsync())
                .ToHashSet();

        var sessions = completedSessions.Where(s => attendedSessionIds.Contains(s.Id)).ToList();

        var totalClasses = sessions.Count;
        var groupClasses = sessions.Count(s => s.Format == "GROUP" || s.Format == "MAT");
        var privateClasses = sessions.Count(s => s.Format == "PRIVATE" || s.Format == "DUO");

        // 3. Attendances in window
        var bookedStatuses = ActiveBookedStatuses;
        var sessionIds = sessions.Select(s => s.Id).ToList();
        var attendances = sessionIds.Count == 0
            ? new List<Attendance>()
            : await _attendances
                .Find(Builders<Attendance>.Filter.And(
                    Builders<Attendance>.Filter.In(a => a.CalendarSessionId, sessionIds),
                    Builders<Attendance>.Filter.In(a => a.Status, bookedStatuses)))
                .ToListAsync();

        // Single class = attendance booking for drop-in (non-package)
        var singleGroupSold = attendances.Count(a =>
        {
            if (string.IsNullOrEmpty(a.CalendarSessionId)) return false;
            var sess = sessions.FirstOrDefault(s => s.Id == a.CalendarSessionId);
            return (sess?.Format == "GROUP" || sess?.Format == "MAT") && string.IsNullOrEmpty(a.PackageInstanceId);
        });
        var singlePrivateSold = attendances.Count(a =>
        {
            if (string.IsNullOrEmpty(a.CalendarSessionId)) return false;
            var sess = sessions.FirstOrDefault(s => s.Id == a.CalendarSessionId);
            return (sess?.Format == "PRIVATE" || sess?.Format == "DUO") && string.IsNullOrEmpty(a.PackageInstanceId);
        });

        // 4. New clients
        var newClients = await _clients
            .CountDocumentsAsync(Builders<Client>.Filter.And(
                Builders<Client>.Filter.Gte(c => c.CreatedAt, range.StartDate),
                Builders<Client>.Filter.Lt(c => c.CreatedAt, range.EndDate)));

        // 5. Packages sold (invoice lines with PACKAGE product type)
        var packagesSold = paidInvoices
            .SelectMany(i => i.Lines)
            .Count(l =>
            {
                var pt = l.ProductTypeSnapshot;
                if (string.IsNullOrEmpty(pt) && !string.IsNullOrEmpty(l.ProductId) && productsById.TryGetValue(l.ProductId, out var p))
                    pt = p.Type;
                return pt == "PACKAGE";
            });

        // 6. Avg group class occupancy
        var groupSessions = sessions.Where(s => s.Format == "GROUP" || s.Format == "MAT").ToList();
        var groupSessionIds = groupSessions.Select(s => s.Id).ToHashSet();
        var groupAttendances = attendances.Count(a =>
            !string.IsNullOrEmpty(a.CalendarSessionId) && groupSessionIds.Contains(a.CalendarSessionId));
        var totalGroupCapacity = groupSessions.Sum(s => s.Capacity);
        var avgOccupancy = totalGroupCapacity > 0
            ? Math.Round((decimal)groupAttendances / totalGroupCapacity * 100m, 1)
            : 0m;

        // Avg daily people: total bookings / days with activity
        var datesWithActivity = sessions.Select(s => s.StartTime.Date).Distinct().ToList();
        var daysCount = Math.Max(1, datesWithActivity.Count);
        var totalBookingsQty = attendances.Sum(a => a.Quantity);

        // 7. Recurring vs one-time
        var cohortEnd = range.EndDate;
        var cohortStart = cohortEnd.AddDays(-90);
        var cohortAtts = await _attendances
            .Find(Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.Gte(a => a.BookedAt, cohortStart),
                Builders<Attendance>.Filter.Lt(a => a.BookedAt, cohortEnd),
                Builders<Attendance>.Filter.In(a => a.Status, bookedStatuses)))
            .Project(a => new { a.ClientId })
            .ToListAsync();
        var attByClient = cohortAtts
            .Where(a => !IsAnonymousClient(a.ClientId))
            .GroupBy(a => a.ClientId!)
            .ToDictionary(g => g.Key, g => g.Count());
        var recurring = attByClient.Count(kv => kv.Value >= 2);
        var oneTime = attByClient.Count(kv => kv.Value == 1);

        // 8. Outstanding package credits
        var activePackages = await _clientPackages
            .Find(Builders<ClientPackage>.Filter.Eq(p => p.Status, "ACTIVE"))
            .ToListAsync();
        var packageClassesOwed = activePackages.Sum(p => p.CreditsRemaining);

        // 9. Monthly projection
        var today = DateTime.UtcNow;
        var daysInMonth = DateTime.DaysInMonth(range.StartDate.Year, range.StartDate.Month);
        var daysSoFar = Math.Max(1, datesWithActivity.Count);
        var monthlyProjection = daysSoFar > 0
            ? Math.Round(totalRevenue / daysSoFar * daysInMonth, 0)
            : 0m;

        return new MonthSummaryKpisDto
        {
            TotalRevenueVnd = totalRevenue,
            SingleClassRevenueVnd = singleClassRevenue,
            PackageRevenueVnd = packageRevenue,
            MerchandiseRevenueVnd = merchandiseRevenue,
            RentalRevenueVnd = rentalRevenue,
            DailyAverageRevenueVnd = Math.Round(totalRevenue / daysCount, 0),
            DailyAverageNewClients = Math.Round((decimal)newClients / daysCount, 1),
            MonthlyProjectionVnd = monthlyProjection,
            DailyAveragePeopleInStudio = Math.Round((decimal)totalBookingsQty / daysCount, 1),
            PackagesSold = packagesSold,
            SingleGroupClassesSold = singleGroupSold,
            SinglePrivateClassesSold = singlePrivateSold,
            NewClients = (int)newClients,
            AvgGroupClassOccupancy = avgOccupancy,
            TotalClasses = totalClasses,
            DailyAverageClasses = Math.Round((decimal)totalClasses / daysCount, 1),
            TotalGroupClasses = groupClasses,
            TotalPrivateClasses = privateClasses,
            TotalBookings = totalBookingsQty,
            RecurringCustomers = recurring,
            OneTimeCustomers = oneTime,
            PackageClassesOwed = packageClassesOwed,
            DaysWithActivity = daysCount,
        };
    }

    /// <inheritdoc />
    public async Task<List<MonthlyClassCountDto>> GetMonthlyClassCountsAsync(AnalyticsRangeQuery range)
    {
        // Classes the studio ACTUALLY taught: non-freelance, COMPLETED sessions
        // that started in the window and had at least one attendee who arrived /
        // checked in. Same "actually ran" rule as GetMonthSummaryAsync, but
        // bucketed per studio-local calendar month instead of one flat total.
        var completedSessions = await _sessions
            .Find(Builders<CalendarSession>.Filter.And(
                Builders<CalendarSession>.Filter.Gte(s => s.StartTime, range.StartDate),
                Builders<CalendarSession>.Filter.Lt(s => s.StartTime, range.EndDate),
                Builders<CalendarSession>.Filter.Eq(s => s.Status, "COMPLETED"),
                Builders<CalendarSession>.Filter.Eq(s => s.IsFreelance, false)))
            .ToListAsync();

        if (completedSessions.Count == 0) return new List<MonthlyClassCountDto>();

        var completedSessionIds = completedSessions.Select(s => s.Id).ToList();
        var attendedSessionIds = (await _attendances.Distinct(
                a => a.CalendarSessionId,
                Builders<Attendance>.Filter.And(
                    Builders<Attendance>.Filter.In(a => a.CalendarSessionId, completedSessionIds),
                    Builders<Attendance>.Filter.In(a => a.Status, AttendedStatuses)))
            .ToListAsync())
            .ToHashSet();

        var sessions = completedSessions.Where(s => attendedSessionIds.Contains(s.Id));

        // Bucket by studio-local month so a late-evening VN class doesn't roll
        // into the next month at the UTC boundary.
        var buckets = sessions
            .GroupBy(s => new DateTime(
                StudioTime.Local(s.StartTime).Year,
                StudioTime.Local(s.StartTime).Month, 1))
            .OrderBy(g => g.Key)
            .Select(g => new MonthlyClassCountDto
            {
                Month = g.Key.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                MonthLabel = g.Key.ToString("MMM yyyy", CultureInfo.InvariantCulture),
                GroupClasses = g.Count(s => s.Format == "GROUP" || s.Format == "MAT"),
                PrivateClasses = g.Count(s => s.Format == "PRIVATE" || s.Format == "DUO"),
                TotalClasses = g.Count(),
            })
            .ToList();

        return buckets;
    }

    /// <inheritdoc />
    public async Task<BusinessSummaryDto> GetBusinessSummaryAsync(AnalyticsRangeQuery range)
    {
        if (range == null) throw new ArgumentNullException(nameof(range));

        // Reuse the month-summary aggregation for revenue / clients / classes /
        // packages / bookings — it already handles any date window.
        var summary = await GetMonthSummaryAsync(range);

        // Operating expenses in the window (exclude CAPEX, matching the P&L /
        // daily-profit definition).
        var expenses = await _expenses
            .Find(Builders<Expense>.Filter.And(
                Builders<Expense>.Filter.Gte(e => e.DateIncurred, range.StartDate),
                Builders<Expense>.Filter.Lt(e => e.DateIncurred, range.EndDate),
                Builders<Expense>.Filter.Ne(e => e.Type, "CAPEX")))
            .ToListAsync();
        var expensesTotal = expenses.Sum(e => e.Amount);

        // Instructor commissions earned in the window (group + private earnings,
        // excluding base salary). Non-persisting payroll calc.
        var commissions = _payroll is null
            ? 0m
            : await _payroll.CalculateTotalCommissionsAsync(range.StartDate, range.EndDate);

        return new BusinessSummaryDto
        {
            RevenueVnd = summary.TotalRevenueVnd,
            ExpensesVnd = expensesTotal,
            CommissionsVnd = commissions,
            ProfitVnd = summary.TotalRevenueVnd - expensesTotal - commissions,
            NewClients = summary.NewClients,
            ClassesHeld = summary.TotalClasses,
            PackagesSold = summary.PackagesSold,
            Bookings = summary.TotalBookings,
        };
    }

    /// <inheritdoc />
    public async Task<List<DailyTimeSeriesDto>> GetDailyTimeSeriesAsync(AnalyticsRangeQuery range, string metric)
    {
        if (range == null) throw new ArgumentNullException(nameof(range));
        var lowerMetric = (metric ?? "revenue").ToLowerInvariant();

        if (lowerMetric == "revenue")
        {
            var payments = await _payments
                .Find(Builders<Payment>.Filter.And(
                    Builders<Payment>.Filter.Gte(p => p.PaymentDate, range.StartDate),
                    Builders<Payment>.Filter.Lt(p => p.PaymentDate, range.EndDate)))
                .Project(p => new { p.PaymentDate, p.AmountPaid, p.InvoiceId })
                .ToListAsync();

            // Net the online (Stripe) pass-through fee out of each payment — it is
            // not studio revenue (mirrors SumCollectedAsync).
            var feeRatio = await FeeRatioByInvoiceAsync(payments.Select(p => p.InvoiceId));

            return payments
                .GroupBy(p => p.PaymentDate.Date)
                .Select(g => new DailyTimeSeriesDto
                {
                    Date = g.Key,
                    Value = g.Sum(p => p.AmountPaid * (1m - (p.InvoiceId != null
                        && feeRatio.TryGetValue(p.InvoiceId, out var r) ? r : 0m))),
                })
                .OrderBy(d => d.Date)
                .ToList();
        }

        if (lowerMetric == "classes")
        {
            var sessions = await _sessions
                .Find(Builders<CalendarSession>.Filter.And(
                    Builders<CalendarSession>.Filter.Gte(s => s.StartTime, range.StartDate),
                    Builders<CalendarSession>.Filter.Lt(s => s.StartTime, range.EndDate),
                    Builders<CalendarSession>.Filter.In(s => s.Status, new[] { "SCHEDULED", "COMPLETED" }),
                    Builders<CalendarSession>.Filter.Eq(s => s.IsFreelance, false)))
                .Project(s => new { s.StartTime })
                .ToListAsync();

            return sessions
                .GroupBy(s => s.StartTime.Date)
                .Select(g => new DailyTimeSeriesDto { Date = g.Key, Value = g.Count() })
                .OrderBy(d => d.Date)
                .ToList();
        }

        if (lowerMetric == "profit")
        {
            // Revenue minus daily-apportioned expenses
            var payments = await _payments
                .Find(Builders<Payment>.Filter.And(
                    Builders<Payment>.Filter.Gte(p => p.PaymentDate, range.StartDate),
                    Builders<Payment>.Filter.Lt(p => p.PaymentDate, range.EndDate)))
                .Project(p => new { p.PaymentDate, p.AmountPaid, p.InvoiceId })
                .ToListAsync();

            var expenses = await _expenses
                .Find(Builders<Expense>.Filter.And(
                    Builders<Expense>.Filter.Gte(e => e.DateIncurred, range.StartDate),
                    Builders<Expense>.Filter.Lt(e => e.DateIncurred, range.EndDate),
                    Builders<Expense>.Filter.Ne(e => e.Type, "CAPEX")))
                .Project(e => new { e.DateIncurred, e.Amount })
                .ToListAsync();

            // Net the online (Stripe) pass-through fee out of revenue before
            // subtracting expenses — the fee is not studio revenue.
            var feeRatio = await FeeRatioByInvoiceAsync(payments.Select(p => p.InvoiceId));

            var revenueByDay = payments
                .GroupBy(p => p.PaymentDate.Date)
                .ToDictionary(g => g.Key, g => g.Sum(p => p.AmountPaid * (1m - (p.InvoiceId != null
                    && feeRatio.TryGetValue(p.InvoiceId, out var r) ? r : 0m))));

            var expenseByDay = expenses
                .GroupBy(e => e.DateIncurred.Date)
                .ToDictionary(g => g.Key, g => g.Sum(e => e.Amount));

            var allDates = revenueByDay.Keys.Union(expenseByDay.Keys).OrderBy(d => d);
            return allDates.Select(d => new DailyTimeSeriesDto
            {
                Date = d,
                Value = (revenueByDay.TryGetValue(d, out var r) ? r : 0m)
                      - (expenseByDay.TryGetValue(d, out var e) ? e : 0m),
            }).ToList();
        }

        throw new ArgumentException($"metric must be one of: revenue, classes, profit. Got: '{metric}'.", nameof(metric));
    }

    /// <inheritdoc />
    public async Task<RevenueBreakdownDto> GetRevenueBreakdownAsync(AnalyticsRangeQuery range)
    {
        if (range == null) throw new ArgumentNullException(nameof(range));

        var paidInvoices = await _invoices
            .Find(Builders<Invoice>.Filter.And(
                Builders<Invoice>.Filter.Eq(i => i.Status, "PAID"),
                Builders<Invoice>.Filter.Gte(i => i.IssueDate, range.StartDate),
                Builders<Invoice>.Filter.Lt(i => i.IssueDate, range.EndDate)))
            .ToListAsync();

        var distinctProductIds = paidInvoices
            .SelectMany(i => i.Lines.Select(l => l.ProductId))
            .Where(pid => !string.IsNullOrEmpty(pid))
            .Distinct()
            .ToList();

        var productsById = distinctProductIds.Count == 0
            ? new Dictionary<string, Product>()
            : (await _products
                .Find(Builders<Product>.Filter.In(p => p.Id, distinctProductIds))
                .ToListAsync())
                .Where(p => p.Id != null)
                .ToDictionary(p => p.Id!, p => p);

        decimal total = 0m, singleClass = 0m, package = 0m, merch = 0m, rental = 0m;

        foreach (var inv in paidInvoices)
        {
            // Exclude the online (Stripe) pass-through fee from revenue — it is not
            // studio earnings (mirrors SumCollectedAsync). The per-line buckets
            // already exclude it (the fee lives on the invoice, never in a line).
            total += inv.TotalNet - inv.OnlineFeeAmount;
            foreach (var line in inv.Lines)
            {
                var pt = line.ProductTypeSnapshot;
                if (string.IsNullOrEmpty(pt) && !string.IsNullOrEmpty(line.ProductId) && productsById.TryGetValue(line.ProductId, out var prod))
                    pt = prod.Type;

                switch (pt)
                {
                    case "PACKAGE": package += line.LineTotal; break;
                    case "MERCHANDISE": merch += line.LineTotal; break;
                    case "FREELANCE_PACKAGE":
                    case "FREELANCE_SINGLE":
                        rental += line.LineTotal;
                        break;
                    default:
                        singleClass += line.LineTotal;
                        break;
                }
            }
        }
        if (rental <= 0m)
            rental = Math.Max(0m, total - singleClass - package - merch);

        return new RevenueBreakdownDto
        {
            TotalRevenueVnd = total,
            SingleClassRevenueVnd = singleClass,
            PackageRevenueVnd = package,
            MerchandiseRevenueVnd = merch,
            RentalRevenueVnd = rental,
        };
    }

    /// <inheritdoc />
    public async Task<List<InstructorPerformanceDto>> GetInstructorPerformanceAsync(AnalyticsRangeQuery range)
    {
        if (range == null) throw new ArgumentNullException(nameof(range));

        var sessions = await _sessions
            .Find(Builders<CalendarSession>.Filter.And(
                Builders<CalendarSession>.Filter.Gte(s => s.StartTime, range.StartDate),
                Builders<CalendarSession>.Filter.Lt(s => s.StartTime, range.EndDate),
                Builders<CalendarSession>.Filter.Eq(s => s.Status, "COMPLETED"),
                Builders<CalendarSession>.Filter.Eq(s => s.IsFreelance, false)))
            .ToListAsync();

        if (sessions.Count == 0) return new List<InstructorPerformanceDto>();

        var sessionIds = sessions.Select(s => s.Id).ToList();
        var attendances = await _attendances
            .Find(Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.In(a => a.CalendarSessionId, sessionIds),
                Builders<Attendance>.Filter.In(a => a.Status, ActiveBookedStatuses)))
            .Project(a => new { a.CalendarSessionId, a.Status })
            .ToListAsync();

        var attBySession = attendances
            .Where(a => !string.IsNullOrEmpty(a.CalendarSessionId))
            .GroupBy(a => a.CalendarSessionId!)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Only classes actually held with attendees: completed sessions that had
        // at least one checked-in attendee (matches the studio class-analytics rule).
        sessions = sessions
            .Where(s => s.Id != null && attBySession.TryGetValue(s.Id, out var a)
                        && a.Any(x => AttendedStatuses.Contains(x.Status)))
            .ToList();
        if (sessions.Count == 0) return new List<InstructorPerformanceDto>();

        // Packages purchased in the window, attributed (last-touch) to the
        // instructor whose class most recently converted the buyer.
        var packagesByInstructor = await ComputePackagesSoldByInstructorAsync(range);

        return sessions
            .GroupBy(s => s.InstructorId ?? "")
            .Select(g =>
            {
                var first = g.First();
                var totalBookings = 0;
                var totalCheckedIn = 0;
                foreach (var s in g)
                {
                    if (s.Id != null && attBySession.TryGetValue(s.Id, out var atts))
                    {
                        totalBookings += atts.Count;
                        totalCheckedIn += atts.Count(a => AttendedStatuses.Contains(a.Status));
                    }
                }
                var totalClasses = g.Count();
                var packagesSold = packagesByInstructor.GetValueOrDefault(g.Key, 0);
                return new InstructorPerformanceDto
                {
                    InstructorId = g.Key,
                    InstructorName = string.IsNullOrWhiteSpace(first.InstructorName) ? "(unassigned)" : first.InstructorName,
                    TotalClasses = totalClasses,
                    GroupClasses = g.Count(s => s.Format == "GROUP" || s.Format == "MAT"),
                    PrivateClasses = g.Count(s => s.Format == "PRIVATE" || s.Format == "DUO"),
                    TotalBookings = totalBookings,
                    TotalCheckedIn = totalCheckedIn,
                    PackagesSold = packagesSold,
                    ClassesPerPackage = packagesSold > 0
                        ? Math.Round((double)totalClasses / packagesSold, 2)
                        : (double?)null,
                };
            })
            .OrderByDescending(r => r.TotalClasses)
            .ToList();
    }

    /// <summary>
    /// Attribute every package PURCHASED within <paramref name="range"/> to the
    /// instructor who most recently converted the buyer: the client's last
    /// attended (CHECKED_IN / ARRIVED) class at or before the purchase
    /// (activation) date — "last-touch" attribution. Returns instructorId →
    /// packages-sold count. A package bought by a client with no prior attended
    /// class is left unattributed (counted for nobody). Small collections
    /// (hundreds of packages, low thousands of attendances) so this runs
    /// in-memory rather than as a server-side aggregation.
    /// </summary>
    private async Task<Dictionary<string, int>> ComputePackagesSoldByInstructorAsync(AnalyticsRangeQuery range)
    {
        var packages = await _clientPackages
            .Find(Builders<ClientPackage>.Filter.And(
                Builders<ClientPackage>.Filter.Gte(p => p.ActivationDate, range.StartDate),
                Builders<ClientPackage>.Filter.Lt(p => p.ActivationDate, range.EndDate)))
            .Project(p => new { p.ClientId, p.ActivationDate })
            .ToListAsync();
        if (packages.Count == 0) return new Dictionary<string, int>();

        var clientIds = packages
            .Select(p => p.ClientId)
            .Where(c => !string.IsNullOrEmpty(c))
            .Distinct()
            .ToList();
        if (clientIds.Count == 0) return new Dictionary<string, int>();

        // Every attended class for those buyers (across all time, not just the
        // window — the converting class may predate the analytics range).
        var atts = await _attendances
            .Find(Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.In(a => a.ClientId, clientIds),
                Builders<Attendance>.Filter.In(a => a.Status, AttendedStatuses)))
            .Project(a => new { a.ClientId, a.CalendarSessionId })
            .ToListAsync();
        if (atts.Count == 0) return new Dictionary<string, int>();

        var attSessionIds = atts
            .Select(a => a.CalendarSessionId)
            .Where(s => !string.IsNullOrEmpty(s))
            .Distinct()
            .ToList();
        var sess = await _sessions
            .Find(Builders<CalendarSession>.Filter.In(s => s.Id, attSessionIds))
            .Project(s => new { s.Id, s.StartTime, s.InstructorId })
            .ToListAsync();
        var sessById = sess
            .Where(s => s.Id != null)
            .ToDictionary(s => s.Id!, s => s);

        // Per client: (classStartTime, instructorId) for attended classes, sorted ascending.
        var attendedByClient = new Dictionary<string, List<(DateTime start, string instr)>>();
        foreach (var a in atts)
        {
            if (string.IsNullOrEmpty(a.CalendarSessionId) ||
                !sessById.TryGetValue(a.CalendarSessionId!, out var s) ||
                string.IsNullOrEmpty(s.InstructorId))
                continue;
            if (!attendedByClient.TryGetValue(a.ClientId, out var list))
            {
                list = new List<(DateTime, string)>();
                attendedByClient[a.ClientId] = list;
            }
            list.Add((s.StartTime, s.InstructorId!));
        }
        foreach (var kv in attendedByClient)
            kv.Value.Sort((x, y) => x.start.CompareTo(y.start));

        var result = new Dictionary<string, int>();
        foreach (var p in packages)
        {
            if (string.IsNullOrEmpty(p.ClientId) ||
                !attendedByClient.TryGetValue(p.ClientId, out var list))
                continue;
            // Last attended class at or before the purchase (activation) date.
            string? instr = null;
            foreach (var e in list)
            {
                if (e.start <= p.ActivationDate) instr = e.instr;
                else break;
            }
            if (instr == null) continue;
            result[instr] = result.GetValueOrDefault(instr, 0) + 1;
        }
        return result;
    }

    /// <inheritdoc />
    public async Task<List<BookingSourceDistributionDto>> GetBookingSourceDistributionAsync(AnalyticsRangeQuery range)
    {
        if (range == null) throw new ArgumentNullException(nameof(range));

        var attendances = await _attendances
            .Find(Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.Gte(a => a.BookedAt, range.StartDate),
                Builders<Attendance>.Filter.Lt(a => a.BookedAt, range.EndDate),
                Builders<Attendance>.Filter.In(a => a.Status, ActiveBookedStatuses)))
            .Project(a => new { a.BookingSource })
            .ToListAsync();

        if (attendances.Count == 0) return new List<BookingSourceDistributionDto>();

        var total = attendances.Count;
        return attendances
            .GroupBy(a => a.BookingSource ?? "UNKNOWN")
            .Select(g => new BookingSourceDistributionDto
            {
                Source = g.Key,
                BookingCount = g.Count(),
                Share = Math.Round((decimal)g.Count() / total, 4),
            })
            .OrderByDescending(r => r.BookingCount)
            .ToList();
    }

    /// <inheritdoc />
    public async Task<List<PaymentMethodDistributionDto>> GetPaymentMethodDistributionAsync(AnalyticsRangeQuery range)
    {
        if (range == null) throw new ArgumentNullException(nameof(range));

        // SPM — aggregate from the Payments collection (real per-invoice
        // {method, amount} tender splits) rather than the single
        // Attendance.PaymentMethod stamp. That stamp collapses a multi-tender
        // invoice (e.g. part CARD + part CASH, or a Stripe deposit + at-studio
        // balance) to ONE method and misattributes the whole booking's value to
        // it. Each Payment row is one real tender line, so both the counts and the
        // revenue now reflect how money actually came in. Return shape is
        // unchanged (Method / BookingCount / RevenueVnd / Share) — BookingCount is
        // now the number of payment lines for that method.
        var payments = await _payments
            .Find(Builders<Payment>.Filter.And(
                Builders<Payment>.Filter.Gte(p => p.PaymentDate, range.StartDate),
                Builders<Payment>.Filter.Lt(p => p.PaymentDate, range.EndDate)))
            .Project(p => new { p.PaymentMethod, p.AmountPaid, p.InvoiceId })
            .ToListAsync();

        if (payments.Count == 0) return new List<PaymentMethodDistributionDto>();

        // Net the online (Stripe) pass-through fee out of each payment's revenue —
        // it is not studio earnings (mirrors SumCollectedAsync).
        var feeRatio = await FeeRatioByInvoiceAsync(payments.Select(p => p.InvoiceId));

        var total = payments.Count;
        return payments
            .GroupBy(p => string.IsNullOrWhiteSpace(p.PaymentMethod) ? "UNKNOWN" : p.PaymentMethod)
            .Select(g => new PaymentMethodDistributionDto
            {
                Method = g.Key,
                BookingCount = g.Count(),
                RevenueVnd = g.Sum(p => p.AmountPaid * (1m - (p.InvoiceId != null
                    && feeRatio.TryGetValue(p.InvoiceId, out var r) ? r : 0m))),
                Share = Math.Round((decimal)g.Count() / total, 4),
            })
            .OrderByDescending(r => r.BookingCount)
            .ToList();
    }

    /// <inheritdoc />
    public async Task<List<MonthlyRevenueExpenseDto>> GetYearlyRevenueExpenseAsync(int year)
    {
        var yearStart = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var yearEnd = new DateTime(year + 1, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var invoicesTask = _payments
            .Find(Builders<Payment>.Filter.And(
                Builders<Payment>.Filter.Gte(p => p.PaymentDate, yearStart),
                Builders<Payment>.Filter.Lt(p => p.PaymentDate, yearEnd)))
            .Project(p => new { p.PaymentDate, p.AmountPaid, p.InvoiceId })
            .ToListAsync();

        var expensesTask = _expenses
            .Find(Builders<Expense>.Filter.And(
                Builders<Expense>.Filter.Gte(e => e.DateIncurred, yearStart),
                Builders<Expense>.Filter.Lt(e => e.DateIncurred, yearEnd),
                Builders<Expense>.Filter.Ne(e => e.Type, "CAPEX")))
            .Project(e => new { e.DateIncurred, e.Amount })
            .ToListAsync();

        await Task.WhenAll(invoicesTask, expensesTask);

        // Net the online (Stripe) pass-through fee out of each payment — it is not
        // studio revenue (mirrors SumCollectedAsync).
        var feeRatio = await FeeRatioByInvoiceAsync(invoicesTask.Result.Select(p => p.InvoiceId));

        var revenueByMonth = invoicesTask.Result
            .GroupBy(i => i.PaymentDate.Month)
            .ToDictionary(g => g.Key, g => g.Sum(i => i.AmountPaid * (1m - (i.InvoiceId != null
                && feeRatio.TryGetValue(i.InvoiceId, out var r) ? r : 0m))));

        var expenseByMonth = expensesTask.Result
            .GroupBy(e => e.DateIncurred.Month)
            .ToDictionary(g => g.Key, g => g.Sum(e => e.Amount));

        var monthNames = new[] { "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec" };
        var result = new List<MonthlyRevenueExpenseDto>(12);
        for (var m = 1; m <= 12; m++)
        {
            result.Add(new MonthlyRevenueExpenseDto
            {
                Month = monthNames[m - 1],
                Year = year,
                RevenueVnd = revenueByMonth.TryGetValue(m, out var r) ? r : 0m,
                ExpensesVnd = expenseByMonth.TryGetValue(m, out var e) ? e : 0m,
            });
        }
        return result;
    }

    // ── Revenue Forecast (card cmsj1j4ai0016hlja7ikbdbec) ────────────────────

    /// <summary>
    /// Maps a session Format onto the ClientPackage credit "bucket" that pays for
    /// it. Package credits are held per format family: PRIVATE/DUO sessions draw
    /// on PRIVATE credits; every group-style session (GROUP/MAT) draws on GROUP
    /// credits. Anything unknown falls back to GROUP.
    /// </summary>
    private static string CreditBucketForFormat(string? format) =>
        (format ?? "GROUP").ToUpperInvariant() switch
        {
            "PRIVATE" => "PRIVATE",
            "DUO" => "PRIVATE",
            _ => "GROUP",
        };

    public async Task<RevenueForecastDto> GetRevenueForecastAsync(DateTime asOfUtc)
    {
        asOfUtc = DateTime.SpecifyKind(asOfUtc, DateTimeKind.Utc);
        var nowLocal = asOfUtc + StudioUtcOffset;

        // Local calendar boundary → back to a UTC instant for the Mongo query.
        DateTime ToUtc(DateTime local) =>
            DateTime.SpecifyKind(local - StudioUtcOffset, DateTimeKind.Utc);

        var todayLocal = nowLocal.Date;
        var todayStart = ToUtc(todayLocal);
        var todayEnd = ToUtc(todayLocal.AddDays(1));
        var tomorrowStart = todayEnd;
        var tomorrowEnd = ToUtc(todayLocal.AddDays(2));

        // ISO week (Monday-anchored) containing the local "today".
        var dow = ((int)todayLocal.DayOfWeek + 6) % 7; // Mon=0 … Sun=6
        var weekMondayLocal = todayLocal.AddDays(-dow);
        var weekStart = ToUtc(weekMondayLocal);
        var weekEnd = ToUtc(weekMondayLocal.AddDays(7));

        var monthFirstLocal = new DateTime(todayLocal.Year, todayLocal.Month, 1, 0, 0, 0);
        var monthStart = ToUtc(monthFirstLocal);
        var monthEnd = ToUtc(monthFirstLocal.AddMonths(1));

        var windows = new (string Period, DateTime Start, DateTime End)[]
        {
            ("TODAY", todayStart, todayEnd),
            ("TOMORROW", tomorrowStart, tomorrowEnd),
            ("THIS_WEEK", weekStart, weekEnd),
            ("THIS_MONTH", monthStart, monthEnd),
        };

        RevenueForecastDto Empty()
        {
            RevenueForecastPeriodDto P(string name, DateTime s, DateTime e) =>
                new() { Period = name, WindowStartUtc = s, WindowEndUtc = e };
            return new RevenueForecastDto
            {
                Today = P("TODAY", todayStart, todayEnd),
                Tomorrow = P("TOMORROW", tomorrowStart, tomorrowEnd),
                ThisWeek = P("THIS_WEEK", weekStart, weekEnd),
                ThisMonth = P("THIS_MONTH", monthStart, monthEnd),
                ComputedAtUtc = DateTime.UtcNow,
            };
        }

        // We forecast only what is STILL TO COME: every window's effective lower
        // bound is max(windowStart, now). Load upcoming sessions from now until the
        // furthest window end so the week bucket stays complete even when it spills
        // past month-end.
        var loadUntil = windows.Max(w => w.End);
        if (loadUntil <= asOfUtc) return Empty();

        var sessions = await _sessions
            .Find(Builders<CalendarSession>.Filter.And(
                Builders<CalendarSession>.Filter.Gte(s => s.StartTime, asOfUtc),
                Builders<CalendarSession>.Filter.Lt(s => s.StartTime, loadUntil),
                Builders<CalendarSession>.Filter.Eq(s => s.Status, "SCHEDULED"),
                Builders<CalendarSession>.Filter.Eq(s => s.IsFreelance, false)))
            .Project(s => new
            {
                s.Id,
                s.StartTime,
                s.Format,
                s.ClassBlueprintId,
                s.DropInPrice,
                s.Origin,
                s.BlockedReason,
            })
            .ToListAsync();

        // Drop admin blocks / non-class holds — they carry no bookable revenue.
        var classSessions = sessions
            .Where(s => !string.IsNullOrEmpty(s.Id)
                        && s.Origin != "BLOCK"
                        && string.IsNullOrEmpty(s.BlockedReason))
            .ToList();
        if (classSessions.Count == 0) return Empty();

        var sessionById = classSessions.ToDictionary(s => s.Id!);
        var sessionIds = classSessions.Select(s => s.Id!).ToList();

        // Per-session drop-in price = the session's price snapshot, else the live
        // blueprint price (historical-integrity fallback, mirrors POS behaviour).
        var needBlueprintPrice = classSessions
            .Where(s => (s.DropInPrice ?? 0m) <= 0m && !string.IsNullOrEmpty(s.ClassBlueprintId))
            .Select(s => s.ClassBlueprintId!)
            .Distinct()
            .ToList();
        var blueprintPrice = new Dictionary<string, decimal>();
        if (needBlueprintPrice.Count > 0)
        {
            var bps = await _blueprints
                .Find(Builders<ClassBlueprint>.Filter.In(b => b.Id, needBlueprintPrice))
                .Project(b => new { b.Id, b.DropInPrice })
                .ToListAsync();
            foreach (var b in bps)
                if (!string.IsNullOrEmpty(b.Id)) blueprintPrice[b.Id!] = b.DropInPrice;
        }

        decimal PriceOfSession(string sessionId)
        {
            var s = sessionById[sessionId];
            if ((s.DropInPrice ?? 0m) > 0m) return s.DropInPrice!.Value;
            if (!string.IsNullOrEmpty(s.ClassBlueprintId)
                && blueprintPrice.TryGetValue(s.ClassBlueprintId!, out var bp)) return bp;
            return 0m;
        }

        // Active UPCOMING bookings on those sessions (a held or confirmed seat).
        var bookings = await _attendances
            .Find(Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.In(a => a.CalendarSessionId, sessionIds),
                Builders<Attendance>.Filter.In(a => a.Status, UpcomingBookedStatuses)))
            .Project(a => new
            {
                a.CalendarSessionId,
                a.ClientId,
                a.Quantity,
                a.PaymentMethod,
                a.PackageInstanceId,
            })
            .ToListAsync();
        if (bookings.Count == 0) return Empty();

        // Client credit balances by format bucket. A booking by a client who
        // already holds credits covering that class type is treated as ALREADY
        // PAID → 0 forecast revenue. We consume the balance chronologically so a
        // client with N credits and >N future bookings only zeroes out N of them;
        // the rest fall back to their drop-in price.
        var clientIds = bookings
            .Where(b => !string.IsNullOrEmpty(b.ClientId) && b.ClientId != EmptyObjectId)
            .Select(b => b.ClientId)
            .Distinct()
            .ToList();

        // (clientId → (bucket → remaining credits)). Only ACTIVE / LOW_BALANCE
        // packages with credits left and not already expired as of now count.
        var creditBalance = new Dictionary<string, Dictionary<string, int>>();
        if (clientIds.Count > 0)
        {
            var pkgs = await _clientPackages
                .Find(Builders<ClientPackage>.Filter.And(
                    Builders<ClientPackage>.Filter.In(p => p.ClientId, clientIds),
                    Builders<ClientPackage>.Filter.In(p => p.Status, new[] { "ACTIVE", "LOW_BALANCE" }),
                    Builders<ClientPackage>.Filter.Gt(p => p.CreditsRemaining, 0)))
                .Project(p => new { p.ClientId, p.Format, p.CreditsRemaining, p.ExpiryDate })
                .ToListAsync();
            foreach (var p in pkgs)
            {
                if (string.IsNullOrEmpty(p.ClientId)) continue;
                if (p.ExpiryDate.HasValue && p.ExpiryDate.Value <= asOfUtc) continue; // already lapsed
                var bucket = CreditBucketForFormat(p.Format);
                if (!creditBalance.TryGetValue(p.ClientId, out var byBucket))
                    creditBalance[p.ClientId] = byBucket = new Dictionary<string, int>();
                byBucket[bucket] = byBucket.GetValueOrDefault(bucket, 0) + p.CreditsRemaining;
            }
        }

        // Walk every upcoming booking in start-time order so credit consumption is
        // chronologically honest, then bucket each into the windows it falls in.
        var ordered = bookings
            .Where(b => !string.IsNullOrEmpty(b.CalendarSessionId)
                        && sessionById.ContainsKey(b.CalendarSessionId!))
            .OrderBy(b => sessionById[b.CalendarSessionId!].StartTime)
            .ToList();

        var acc = windows.ToDictionary(w => w.Period, _ => new RevenueForecastPeriodDto());
        foreach (var (period, _, _) in windows)
        {
            acc[period].Period = period;
        }

        foreach (var b in ordered)
        {
            var session = sessionById[b.CalendarSessionId!];
            var startUtc = session.StartTime;
            var qty = b.Quantity <= 0 ? 1 : b.Quantity;
            var price = PriceOfSession(b.CalendarSessionId!);
            var bucket = CreditBucketForFormat(session.Format);

            // How many of this booking's seats are covered by a package credit.
            var explicitCredit = string.Equals(b.PaymentMethod, "PACKAGE_CREDIT", StringComparison.OrdinalIgnoreCase)
                                  || !string.IsNullOrEmpty(b.PackageInstanceId);

            int coveredSeats;
            var hasClient = !string.IsNullOrEmpty(b.ClientId)
                            && creditBalance.TryGetValue(b.ClientId!, out _);
            var available = 0;
            if (hasClient) creditBalance[b.ClientId!].TryGetValue(bucket, out available);

            if (explicitCredit)
            {
                // Already flagged to pay by credit → fully covered (already paid).
                coveredSeats = qty;
                if (hasClient) creditBalance[b.ClientId!][bucket] = Math.Max(0, available - qty);
            }
            else
            {
                coveredSeats = Math.Min(available, qty);
                if (coveredSeats > 0) creditBalance[b.ClientId!][bucket] = available - coveredSeats;
            }

            var chargedSeats = qty - coveredSeats;
            var revenue = chargedSeats * price;
            var isChargeable = chargedSeats > 0 && price > 0m;

            foreach (var (period, wStart, wEnd) in windows)
            {
                // Only count what is still to come inside the window.
                var lower = wStart > asOfUtc ? wStart : asOfUtc;
                if (startUtc < lower || startUtc >= wEnd) continue;
                var slot = acc[period];
                slot.TotalBookings += 1;
                slot.ForecastVnd += revenue;
                if (isChargeable) slot.ChargeableBookings += 1;
                else slot.CreditCoveredBookings += 1;
            }
        }

        foreach (var (period, wStart, wEnd) in windows)
        {
            acc[period].WindowStartUtc = wStart;
            acc[period].WindowEndUtc = wEnd;
        }

        return new RevenueForecastDto
        {
            Today = acc["TODAY"],
            Tomorrow = acc["TOMORROW"],
            ThisWeek = acc["THIS_WEEK"],
            ThisMonth = acc["THIS_MONTH"],
            ComputedAtUtc = DateTime.UtcNow,
        };
    }

    // ── Show Rate: new vs recurring (card cmsj1mpq00018hljajup3qtb3) ──────────
    //
    // Show rate = attended ÷ booked over the selected period, where:
    //   • "booked"   = FINALIZED attendances whose session started in the window —
    //                  i.e. the class ran and the outcome is known: CHECKED_IN /
    //                  ARRIVED (attended) or NO_SHOW (booked-but-absent).
    //                  RESERVED / BOOKED (still in the future), CANCELLED,
    //                  LATE_CANCEL and RESCHEDULED are excluded — they never
    //                  reached a show/no-show verdict.
    //   • "attended" = CHECKED_IN / ARRIVED.
    //
    // NEW vs RECURRING is decided PER attendance from the client's history at the
    // time of that class:
    //   • NEW       = the client had NO prior attended (CHECKED_IN/ARRIVED) class
    //                 before this session's start — this is (among) their first
    //                 ever visit(s).
    //   • RECURRING = the client had ≥1 prior attended class before this session.
    // Anonymous rows (no ClientId / 24-zero id) are excluded — they can't be
    // attributed to a person's history.

    public async Task<ShowRateDto> GetShowRateAsync(AnalyticsRangeQuery range)
    {
        if (range == null) throw new ArgumentNullException(nameof(range));

        var result = new ShowRateDto
        {
            New = new ShowRateCohortDto { Cohort = "NEW" },
            Recurring = new ShowRateCohortDto { Cohort = "RECURRING" },
            RangeStartUtc = range.StartDate,
            RangeEndUtc = range.EndDate,
        };

        // Sessions that ran in the window (any non-cancelled/blocked session that
        // has a start-time inside the range). We key attendances to these to get a
        // reliable class start-time for both the window filter and the "prior
        // attendance" comparison.
        var windowSessions = await _sessions
            .Find(Builders<CalendarSession>.Filter.And(
                Builders<CalendarSession>.Filter.Gte(s => s.StartTime, range.StartDate),
                Builders<CalendarSession>.Filter.Lt(s => s.StartTime, range.EndDate)))
            .Project(s => new { s.Id, s.StartTime })
            .ToListAsync();
        if (windowSessions.Count == 0) return result;

        var windowStartById = windowSessions
            .Where(s => !string.IsNullOrEmpty(s.Id))
            .ToDictionary(s => s.Id!, s => s.StartTime);
        var windowSessionIds = windowStartById.Keys.ToList();

        // Finalized attendances (attended or no-show) on those sessions.
        var finalized = await _attendances
            .Find(Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.In(a => a.CalendarSessionId, windowSessionIds),
                Builders<Attendance>.Filter.In(a => a.Status, FinalizedShowStatuses)))
            .Project(a => new { a.CalendarSessionId, a.ClientId, a.Status })
            .ToListAsync();
        if (finalized.Count == 0) return result;

        var cohortClientIds = finalized
            .Where(a => !string.IsNullOrEmpty(a.ClientId) && a.ClientId != EmptyObjectId)
            .Select(a => a.ClientId)
            .Distinct()
            .ToList();
        if (cohortClientIds.Count == 0) return result;

        // Every attended class (any time) for the cohort clients, so we can tell
        // whether a given class was preceded by an earlier visit. Attendances have
        // no class time of their own, so we resolve it via their session.
        var attended = await _attendances
            .Find(Builders<Attendance>.Filter.And(
                Builders<Attendance>.Filter.In(a => a.ClientId, cohortClientIds),
                Builders<Attendance>.Filter.In(a => a.Status, AttendedStatuses)))
            .Project(a => new { a.CalendarSessionId, a.ClientId })
            .ToListAsync();

        var attendedSessionIds = attended
            .Where(a => !string.IsNullOrEmpty(a.CalendarSessionId))
            .Select(a => a.CalendarSessionId!)
            .Distinct()
            .ToList();

        // Resolve start-times for attended sessions not already in the window map.
        var startTimeById = new Dictionary<string, DateTime>(windowStartById);
        var missingStartIds = attendedSessionIds.Where(id => !startTimeById.ContainsKey(id)).ToList();
        if (missingStartIds.Count > 0)
        {
            var extra = await _sessions
                .Find(Builders<CalendarSession>.Filter.In(s => s.Id, missingStartIds))
                .Project(s => new { s.Id, s.StartTime })
                .ToListAsync();
            foreach (var s in extra)
                if (!string.IsNullOrEmpty(s.Id)) startTimeById[s.Id!] = s.StartTime;
        }

        // Per-client sorted list of attended class times.
        var attendedTimesByClient = attended
            .Where(a => !string.IsNullOrEmpty(a.ClientId)
                        && !string.IsNullOrEmpty(a.CalendarSessionId)
                        && startTimeById.ContainsKey(a.CalendarSessionId!))
            .GroupBy(a => a.ClientId!)
            .ToDictionary(
                g => g.Key,
                g => g.Select(a => startTimeById[a.CalendarSessionId!]).OrderBy(t => t).ToList());

        foreach (var a in finalized)
        {
            if (string.IsNullOrEmpty(a.ClientId) || a.ClientId == EmptyObjectId) continue;
            if (string.IsNullOrEmpty(a.CalendarSessionId)
                || !windowStartById.TryGetValue(a.CalendarSessionId!, out var thisStart)) continue;

            var hasPrior = attendedTimesByClient.TryGetValue(a.ClientId!, out var times)
                           && times.Any(t => t < thisStart);
            var cohort = hasPrior ? result.Recurring : result.New;

            cohort.Booked += 1;
            if (AttendedStatuses.Contains(a.Status)) cohort.Attended += 1;
        }

        result.New.ShowRatePct = result.New.Booked > 0
            ? Math.Round((decimal)result.New.Attended / result.New.Booked * 100m, 1)
            : 0m;
        result.Recurring.ShowRatePct = result.Recurring.Booked > 0
            ? Math.Round((decimal)result.Recurring.Attended / result.Recurring.Booked * 100m, 1)
            : 0m;

        return result;
    }
}
