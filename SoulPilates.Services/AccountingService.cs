using MongoDB.Driver;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Exceptions;
using SoulPilates.Core.Interfaces;
using SoulPilates.Core.Notifications;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

/// <summary>
/// Mongo-backed accounting service. Owns the month-end washout pipeline:
/// <list type="number">
///   <item>Aggregate revenue (per category + per payment method) from <c>Invoices</c>+<c>Payments</c>.</item>
///   <item>Aggregate fixed expenses + payroll + capital depreciation.</item>
///   <item>Compute net before allocations.</item>
///   <item>Pull effective allocation % via <see cref="ISettingsService"/> (P2-S01).</item>
///   <item>Slice into Marketing / Savings / Owners pools.</item>
///   <item>Pull active owners via <see cref="IOwnerService"/> (P2-S02).</item>
///   <item>Emit one <see cref="OwnerDistribution"/> per active owner with their pool share.</item>
/// </list>
/// All steps are idempotent — re-running on the same (month, year) upserts the
/// washout AND replaces all owner distributions for that month.
/// </summary>
public class AccountingService : IAccountingService
{
    private readonly IMongoCollection<Expense> _expenses;
    private readonly IMongoCollection<CapitalInvestment> _capital;
    private readonly IMongoCollection<MonthlyWashout> _washouts;
    private readonly IMongoCollection<PayrollRun> _payrolls;
    private readonly IMongoCollection<Invoice> _invoices;
    private readonly IMongoCollection<Payment> _payments;
    private readonly IMongoCollection<Product> _products;
    private readonly IMongoCollection<OwnerDistribution> _distributions;
    private readonly IMongoCollection<StaffPayable> _staffPayables;
    private readonly IMongoCollection<ReimbursementSettleBatch> _settleBatches;
    private readonly IMongoCollection<Bonus> _bonuses;
    private readonly IMongoCollection<OwnerProfile> _ownerProfiles;
    private readonly IMongoCollection<RefereePayout> _refereePayouts;
    private readonly IMongoCollection<PartnerPayable> _partnerPayables;
    private readonly IMongoCollection<Partner> _partners;

    private readonly ISettingsService _settings;
    private readonly IOwnerService _owners;
    private readonly IOwnerLoanService _loans;
    private readonly IAuditLogger _audit;
    private readonly INotificationPublisher _notifications;
    private readonly IMongoCollection<Staff> _staffCollection;
    private readonly IPayrollService _payrollService;
    private readonly IReceptionistKpiService _receptionistKpi;
    private readonly IStaffKpiService _staffKpi;

    public AccountingService(MongoDbContext dbContext, ISettingsService settings, IOwnerService owners, IOwnerLoanService loans, IAuditLogger audit, INotificationPublisher notifications, IPayrollService payrollService, IReceptionistKpiService receptionistKpi, IStaffKpiService staffKpi)
    {
        _expenses = dbContext.GetCollection<Expense>("Expenses");
        _capital = dbContext.GetCollection<CapitalInvestment>("CapitalInvestments");
        _washouts = dbContext.GetCollection<MonthlyWashout>("MonthlyWashouts");
        _payrolls = dbContext.GetCollection<PayrollRun>("PayrollRuns");
        _invoices = dbContext.GetCollection<Invoice>("Invoices");
        _payments = dbContext.GetCollection<Payment>("Payments");
        _products = dbContext.GetCollection<Product>("Products");
        _distributions = dbContext.GetCollection<OwnerDistribution>("OwnerDistributions");
        _staffPayables = dbContext.GetCollection<StaffPayable>("StaffPayables");
        _settleBatches = dbContext.GetCollection<ReimbursementSettleBatch>("ReimbursementSettleBatches");
        _bonuses = dbContext.GetCollection<Bonus>("Bonuses");
        _ownerProfiles = dbContext.GetCollection<OwnerProfile>("OwnerProfiles");
        _refereePayouts = dbContext.GetCollection<RefereePayout>("RefereePayouts");
        _partnerPayables = dbContext.GetCollection<PartnerPayable>("PartnerPayables");
        _partners = dbContext.GetCollection<Partner>("Partners");
        _staffCollection = dbContext.GetCollection<Staff>("Staff");

        _settings = settings;
        _owners = owners;
        _loans = loans;
        _audit = audit;
        _notifications = notifications;
        _payrollService = payrollService;
        _receptionistKpi = receptionistKpi;
        _staffKpi = staffKpi;

        // Compound index on (Year, Month, OwnerStaffId) — distributions are queried
        // either per-month or per-owner-per-month, both well-covered by this key.
        var keys = Builders<OwnerDistribution>.IndexKeys
            .Ascending(d => d.Year)
            .Ascending(d => d.Month)
            .Ascending(d => d.OwnerStaffId);
        var opts = new CreateIndexOptions { Unique = true, Name = "ux_year_month_owner" };
        _distributions.Indexes.CreateOne(new CreateIndexModel<OwnerDistribution>(keys, opts));

        // StaffPayables: same (Year, Month, StaffName) compound key.
        var spKeys = Builders<StaffPayable>.IndexKeys
            .Ascending(s => s.Year)
            .Ascending(s => s.Month)
            .Ascending(s => s.StaffName);
        _staffPayables.Indexes.CreateOne(new CreateIndexModel<StaffPayable>(spKeys,
            new CreateIndexOptions { Unique = true, Name = "ux_year_month_staff" }));

        // Bonuses: (Year, Month) compound — every list query is month-scoped.
        var bKeys = Builders<Bonus>.IndexKeys
            .Ascending(b => b.Year)
            .Ascending(b => b.Month);
        _bonuses.Indexes.CreateOne(new CreateIndexModel<Bonus>(bKeys,
            new CreateIndexOptions { Name = "ix_year_month" }));

        // P2-S10: PartnerPayables — (Year, Month, PartnerId) is the natural compound key
        // and is unique because we emit at most one row per partner per month.
        var ppKeys = Builders<PartnerPayable>.IndexKeys
            .Ascending(p => p.Year)
            .Ascending(p => p.Month)
            .Ascending(p => p.PartnerId);
        _partnerPayables.Indexes.CreateOne(new CreateIndexModel<PartnerPayable>(ppKeys,
            new CreateIndexOptions { Unique = true, Name = "ux_year_month_partner" }));
    }

    /// <summary>
    /// Reusable guard — throws <see cref="LockedWashoutException"/> if the
    /// month implied by <paramref name="year"/>/<paramref name="month"/> has a
    /// <c>MonthlyWashout</c> row with <c>Locked=true</c>. Called from every
    /// accounting mutator that touches a financial period.
    ///
    /// <para>
    /// Designed to be the canonical "is this period closed?" check across the
    /// codebase — if you find yourself querying <c>_washouts</c> for the same
    /// purpose, call this instead. Centralising it means a future change to
    /// the locking semantics (e.g. quarter-level locking) only edits one place.
    /// </para>
    /// </summary>
    private async Task AssertMonthNotLockedAsync(int year, int month)
    {
        var washout = await _washouts
            .Find(w => w.Year == year && w.Month == month)
            .FirstOrDefaultAsync();
        if (washout is { Locked: true })
        {
            throw new LockedWashoutException(year, month);
        }
    }

    public async Task<Expense> LogExpenseAsync(Expense expense)
    {
        // Refuse to attach an expense to a closed month — the washout numbers
        // have already been signed off.
        await AssertMonthNotLockedAsync(expense.DateIncurred.Year, expense.DateIncurred.Month);

        await _expenses.InsertOneAsync(expense);
        await _audit.LogAsync(
            action: "CREATE",
            entityType: "Expense",
            entityId: expense.Id!,
            entityLabel: expense.Category,
            after: new
            {
                expense.Category,
                expense.Amount,
                expense.PaidBy,
                expense.StaffName,
                expense.DateIncurred,
                expense.Description,
                expense.FundSource,
            });
        return expense;
    }

    public async Task<IEnumerable<Expense>> GetExpensesAsync(int month, int year)
    {
        var start = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddMonths(1).AddTicks(-1);
        return await _expenses.Find(e => e.DateIncurred >= start && e.DateIncurred <= end).ToListAsync();
    }

    /// <summary>
    /// Every active staff member with their salary for the given month, read from
    /// the salary-tagged expense (SalaryForStaffId). Drives the Monthly Salaries
    /// editor. Staff with no salary set for the month come back with Amount 0.
    /// </summary>
    public async Task<IReadOnlyList<MonthlySalaryRow>> GetMonthlySalariesAsync(int year, int month)
    {
        var start = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddMonths(1).AddTicks(-1);

        var staff = await _staffCollection.Find(s => s.IsActive).ToListAsync();
        var salaryExpenses = await _expenses
            .Find(e => e.SalaryForStaffId != null
                    && e.DateIncurred >= start && e.DateIncurred <= end)
            .ToListAsync();
        var byStaff = salaryExpenses
            .GroupBy(e => e.SalaryForStaffId!)
            .ToDictionary(g => g.Key, g => g.Sum(e => e.Amount));

        return staff
            .OrderBy(s => s.Name)
            .Select(s => new MonthlySalaryRow
            {
                StaffId = s.Id!,
                StaffName = s.Name,
                Role = s.Role,
                Amount = byStaff.TryGetValue(s.Id!, out var amt) ? amt : 0m,
            })
            .ToList();
    }

    /// <summary>
    /// Set a staff member's salary for a month. Replaces any prior salary line
    /// for that staff+month; a zero amount clears it. Stored as a salary-tagged
    /// OPEX expense so it flows into the washout like any other cost.
    /// </summary>
    public async Task SetMonthlySalaryAsync(string staffId, int year, int month, decimal amount)
    {
        var start = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddMonths(1).AddTicks(-1);

        await _expenses.DeleteManyAsync(e => e.SalaryForStaffId == staffId
            && e.DateIncurred >= start && e.DateIncurred <= end);

        if (amount <= 0m) return;

        var staff = await _staffCollection.Find(s => s.Id == staffId).FirstOrDefaultAsync();
        var name = staff?.Name ?? "Staff";
        var category = staff?.Role == "OWNER" ? "Management Salary" : "Staff Salaries";

        await _expenses.InsertOneAsync(new Expense
        {
            Category = category,
            Description = $"Salary — {name} — {year}-{month:D2}",
            Amount = amount,
            DateIncurred = new DateTime(year, month, 15, 0, 0, 0, DateTimeKind.Utc),
            Type = "OPEX",
            PaidBy = "COMPANY",
            EnteredByUserId = "salary-editor",
            Frequency = "MONTHLY",
            PaidStatus = "PAID",
            PaymentMethod = "BANK_TRANSFER",
            FundSource = "OPERATIONS",
            StaffName = name,
            SalaryForStaffId = staffId,
            CreatedAt = DateTime.UtcNow,
        });
    }

    public async Task<Expense> MarkExpensePaidAsync(string expenseId)
    {
        // Look up the existing row up-front so we can: (a) 404 properly when
        // the id is bogus, (b) emit a before/after audit pair, and (c) keep
        // the operation idempotent — if it's already paid we skip the write
        // entirely (no audit churn, no jittery UpdatedAt bumps).
        var existing = await _expenses.Find(e => e.Id == expenseId).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException($"Expense {expenseId} not found.");

        // Flipping an expense to PAID changes downstream cash-flow analytics for
        // the month the expense lives in — reject if that month is locked.
        await AssertMonthNotLockedAsync(existing.DateIncurred.Year, existing.DateIncurred.Month);

        if (existing.PaidStatus == "PAID" && existing.OutstandingAmount == 0m)
            return existing;

        var before = new { existing.PaidStatus, existing.OutstandingAmount };

        await _expenses.UpdateOneAsync(
            e => e.Id == expenseId,
            Builders<Expense>.Update
                .Set(e => e.PaidStatus, "PAID")
                .Set(e => e.OutstandingAmount, 0m)
                .Set(e => e.UpdatedAt, DateTime.UtcNow));

        existing.PaidStatus = "PAID";
        existing.OutstandingAmount = 0m;
        existing.UpdatedAt = DateTime.UtcNow;

        await _audit.LogAsync(
            action: "UPDATE",
            entityType: "Expense",
            entityId: expenseId,
            entityLabel: existing.Category,
            before: before,
            after: new { existing.PaidStatus, existing.OutstandingAmount });

        return existing;
    }

    /// <summary>
    /// Edit an existing expense — including moving it to a different
    /// <see cref="Expense.DateIncurred"/> (expenses are sometimes logged late).
    /// Both the old and the new month must be unlocked, since changing the date
    /// shifts the expense out of one month's washout/analytics and into another's.
    /// Identity and provenance fields (Id, CreatedAt, EnteredByUserId) and the
    /// reimbursement-settlement block are preserved; everything else is editable.
    /// </summary>
    public async Task<Expense> UpdateExpenseAsync(string expenseId, Expense updated)
    {
        var existing = await _expenses.Find(e => e.Id == expenseId).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException($"Expense {expenseId} not found.");

        var newDate = DateTime.SpecifyKind(updated.DateIncurred, DateTimeKind.Utc);

        // Guard BOTH the month it leaves and the month it lands in.
        await AssertMonthNotLockedAsync(existing.DateIncurred.Year, existing.DateIncurred.Month);
        if (newDate.Year != existing.DateIncurred.Year || newDate.Month != existing.DateIncurred.Month)
            await AssertMonthNotLockedAsync(newDate.Year, newDate.Month);

        var before = new
        {
            existing.Category, existing.Amount, existing.DateIncurred,
            existing.Description, existing.PaidStatus, existing.FundSource,
        };

        var paidStatus = string.IsNullOrWhiteSpace(updated.PaidStatus) ? existing.PaidStatus : updated.PaidStatus;
        var outstanding = paidStatus == "PAID" ? 0m : updated.OutstandingAmount;

        await _expenses.UpdateOneAsync(
            e => e.Id == expenseId,
            Builders<Expense>.Update
                .Set(e => e.Category, updated.Category)
                .Set(e => e.Description, updated.Description)
                .Set(e => e.Amount, updated.Amount)
                .Set(e => e.DateIncurred, newDate)
                .Set(e => e.Type, updated.Type)
                .Set(e => e.PaidBy, updated.PaidBy)
                .Set(e => e.StaffName, updated.StaffName)
                .Set(e => e.Frequency, updated.Frequency)
                .Set(e => e.PaidStatus, paidStatus)
                .Set(e => e.OutstandingAmount, outstanding)
                .Set(e => e.PaymentMethod, updated.PaymentMethod)
                .Set(e => e.VendorName, updated.VendorName)
                .Set(e => e.FundSource, updated.FundSource)
                .Set(e => e.UpdatedAt, DateTime.UtcNow));

        var after = await _expenses.Find(e => e.Id == expenseId).FirstOrDefaultAsync();
        await _audit.LogAsync(
            action: "UPDATE",
            entityType: "Expense",
            entityId: expenseId,
            entityLabel: updated.Category,
            before: before,
            after: new
            {
                after!.Category, after.Amount, after.DateIncurred,
                after.Description, after.PaidStatus, after.FundSource,
            });

        return after!;
    }

    public async Task<CapitalInvestment> LogCapitalInvestmentAsync(CapitalInvestment investment)
    {
        // Capital affects the washout via depreciation; refuse to log against a
        // closed month so historical washouts stay frozen.
        await AssertMonthNotLockedAsync(investment.PurchaseDate.Year, investment.PurchaseDate.Month);

        await _capital.InsertOneAsync(investment);
        await _audit.LogAsync(
            action: "CREATE",
            entityType: "CapitalInvestment",
            entityId: investment.Id!,
            entityLabel: investment.AssetName,
            after: new
            {
                investment.AssetName,
                investment.PurchaseAmount,
                investment.PurchaseDate,
                investment.DepreciationMonths,
                investment.MonthlyDepreciationAmount,
                investment.IsPreOpening,
            });
        return investment;
    }

    public async Task<IReadOnlyList<OwnerDistribution>> ListOwnerDistributionsAsync(int month, int year)
    {
        return await _distributions
            .Find(d => d.Year == year && d.Month == month)
            .ToListAsync();
    }

    public async Task<IReadOnlyList<StaffPayable>> ListStaffPayablesAsync(int month, int year)
    {
        return await _staffPayables
            .Find(s => s.Year == year && s.Month == month)
            .SortBy(s => s.StaffName)
            .ToListAsync();
    }

    // ----- P2-S05: Reimbursement workflow -----------------------------------

    public async Task<IReadOnlyList<Expense>> GetOutstandingReimbursementsAsync(string staffName)
    {
        if (string.IsNullOrWhiteSpace(staffName)) return Array.Empty<Expense>();
        var canonical = staffName.Trim();
        // Mongo regex anchor for case-insensitive equality on a trimmed StaffName.
        var pattern = new MongoDB.Bson.BsonRegularExpression(
            $"^{System.Text.RegularExpressions.Regex.Escape(canonical)}$", "i");
        var filter = Builders<Expense>.Filter.And(
            Builders<Expense>.Filter.Eq(e => e.PaidBy, "STAFF"),
            Builders<Expense>.Filter.Eq(e => e.ReimbursementSettled, false),
            Builders<Expense>.Filter.Regex(e => e.StaffName, pattern));
        return await _expenses.Find(filter).SortBy(e => e.DateIncurred).ToListAsync();
    }

    public async Task<IReadOnlyList<OutstandingReimbursementGroup>> GetOutstandingReimbursementsSummaryAsync()
    {
        var unsettled = await _expenses.Find(
            Builders<Expense>.Filter.And(
                Builders<Expense>.Filter.Eq(e => e.PaidBy, "STAFF"),
                Builders<Expense>.Filter.Eq(e => e.ReimbursementSettled, false)))
            .ToListAsync();

        return unsettled
            .Where(e => !string.IsNullOrWhiteSpace(e.StaffName))
            // Group on the trimmed-lower form so "Nhi" and " nhi " merge; keep the
            // first-seen casing for display.
            .GroupBy(e => e.StaffName!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => new OutstandingReimbursementGroup
            {
                StaffName = g.First().StaffName!.Trim(),
                TotalAmount = g.Sum(e => e.Amount),
                ExpenseCount = g.Count(),
            })
            .OrderByDescending(g => g.TotalAmount)
            .ToList();
    }

    public async Task<ReimbursementSettleBatch> SettleReimbursementsAsync(
        string staffName, IEnumerable<string> expenseIds, int year, int month, string settledByUserId)
    {
        if (string.IsNullOrWhiteSpace(staffName))
            throw new InvalidOperationException("Staff name is required.");
        if (month < 1 || month > 12)
            throw new InvalidOperationException("Month must be between 1 and 12.");

        var ids = expenseIds?.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList() ?? new();
        // Filter to the actually-settle-able ones: belong to this staff, PaidBy=STAFF,
        // and not yet settled. Idempotent: already-settled ids are skipped silently.
        var canonical = staffName.Trim();
        var pattern = new MongoDB.Bson.BsonRegularExpression(
            $"^{System.Text.RegularExpressions.Regex.Escape(canonical)}$", "i");
        var settleable = ids.Count == 0 ? new List<Expense>() : await _expenses.Find(
            Builders<Expense>.Filter.And(
                Builders<Expense>.Filter.In(e => e.Id, ids),
                Builders<Expense>.Filter.Eq(e => e.PaidBy, "STAFF"),
                Builders<Expense>.Filter.Eq(e => e.ReimbursementSettled, false),
                Builders<Expense>.Filter.Regex(e => e.StaffName, pattern)))
            .ToListAsync();

        var batch = new ReimbursementSettleBatch
        {
            StaffName = canonical,
            Year = year,
            Month = month,
            ExpenseIds = settleable.Select(e => e.Id!).ToList(),
            TotalAmount = settleable.Sum(e => e.Amount),
            SettledByUserId = settledByUserId,
            SettledAt = DateTime.UtcNow,
        };
        await _settleBatches.InsertOneAsync(batch);

        // Resolve the recipient's owner-status NOW (settle-time) so the
        // washout reader can route this expense deterministically even if the
        // staff member is later promoted to/demoted from owner. (P5 snapshot.)
        var roster = await _owners.ListAsync();
        var matchingOwner = roster.FirstOrDefault(o =>
            o.IsActiveOwner &&
            !string.IsNullOrWhiteSpace(o.Name) &&
            string.Equals(o.Name.Trim(), canonical, StringComparison.OrdinalIgnoreCase));
        var snapshotRecipientType = matchingOwner is not null ? "OWNER" : "STAFF";
        var snapshotOwnerStaffId = matchingOwner?.StaffId;

        if (settleable.Count > 0)
        {
            await _expenses.UpdateManyAsync(
                Builders<Expense>.Filter.In(e => e.Id, batch.ExpenseIds),
                Builders<Expense>.Update
                    .Set(e => e.ReimbursementSettled, true)
                    .Set(e => e.SettledOn, batch.SettledAt)
                    .Set(e => e.SettledForYear, year)
                    .Set(e => e.SettledForMonth, month)
                    .Set(e => e.SettledInBatchId, batch.Id)
                    .Set(e => e.SettledAsRecipientType, snapshotRecipientType)
                    .Set(e => e.SettledAsOwnerStaffId, snapshotOwnerStaffId));
        }

        // P5-PWA — ReimbursementSettled push. Notify the recipient staff
        // (so they know they've been paid) plus Admin users for audit.
        if (batch.TotalAmount > 0)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var payload = new PushPayload
                    {
                        Title = "✅ Reimbursement settled",
                        Body  = $"VND {batch.TotalAmount:N0} paid to {batch.StaffName} for {year}-{month:D2}",
                        Icon  = "/icons/icon-192.png",
                        Badge = "/icons/icon-192.png",
                        Url   = "/admin/washout",
                        Tag   = $"reimburse-{batch.Id}",
                    };

                    // Try to find the staff member's login UserId via name match.
                    var staffPattern = new MongoDB.Bson.BsonRegularExpression(
                        $"^{System.Text.RegularExpressions.Regex.Escape(canonical)}$", "i");
                    var staff = await _staffCollection
                        .Find(Builders<Staff>.Filter.Regex(s => s.Name, staffPattern))
                        .FirstOrDefaultAsync();
                    if (staff is not null && !string.IsNullOrWhiteSpace(staff.UserId))
                    {
                        await _notifications.PublishAsync(
                            staff.UserId, NotificationCategory.ReimbursementSettled, payload);
                    }

                    // Also ping admins.
                    await _notifications.PublishToRolesAsync(
                        new[] { "Admin", "Owner" }, NotificationCategory.ReimbursementSettled, payload);
                }
                catch { /* publisher already logs */ }
            });
        }

        return batch;
    }

    public async Task<MonthlyWashout> ComputeMonthlyWashoutAsync(int month, int year)
    {
        // ── Lock check ───────────────────────────────────────────────────────
        // Once admin clicks "Lock month" (P2-S07) we refuse to recompute. The
        // bank transfers have likely already gone out at that point and a silent
        // re-shape would break the audit trail.
        var existing = await _washouts
            .Find(w => w.Year == year && w.Month == month)
            .FirstOrDefaultAsync();
        if (existing is { Locked: true })
        {
            throw new InvalidOperationException(
                $"Washout for {year}-{month:D2} is locked and cannot be recomputed. Unlock it first.");
        }

        var start = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddMonths(1).AddTicks(-1);

        // ── Revenue (invoices + their payments for the per-method split) ─────
        // VOIDED invoices are cancelled and must never count toward revenue.
        var invoices = await _invoices
            .Find(i => i.IssueDate >= start && i.IssueDate <= end && i.Status != "VOIDED")
            .ToListAsync();

        // Cash-basis revenue (studio policy): count only money ACTUALLY received in
        // the period on these non-voided invoices — never the full invoiced amount.
        // Unpaid package purchases and the uncollected balance of deposit bookings
        // stay out of revenue until the cash arrives, so no-shows and unpaid
        // balances can't overstate income. Matched by both invoice scope AND
        // payment date so late payments land in the month the money came in.
        var invoiceIds = invoices.Where(i => i.Id != null).Select(i => i.Id!).ToList();
        var monthPayments = invoiceIds.Count == 0
            ? new List<Payment>()
            : await _payments
                .Find(p => invoiceIds.Contains(p.InvoiceId) && p.PaymentDate >= start && p.PaymentDate <= end)
                .ToListAsync();

        // The online (Stripe) pass-through fee is a cost the customer reimburses,
        // NOT studio revenue. Net it out of every revenue surface here EXACTLY as
        // AnalyticsService does (per-invoice OnlineFeeAmount / TotalNet ratio applied
        // to each collected amount) so the washout / P&L agrees with the dashboard.
        // The fee is still stored + printed on the invoice — only revenue nets it out.
        var feeRatioByInvoice = invoices
            .Where(i => i.Id != null)
            .ToDictionary(i => i.Id!, i => OnlineFeeRatio(i.OnlineFeeAmount, i.TotalNet));
        decimal RevenueOf(Payment p) =>
            !string.IsNullOrEmpty(p.InvoiceId) && feeRatioByInvoice.TryGetValue(p.InvoiceId, out var ratio)
                ? p.AmountPaid * (1m - ratio)
                : p.AmountPaid;

        var totalSales = monthPayments.Sum(RevenueOf);
        var revenueByMethod = monthPayments
            .GroupBy(p => string.IsNullOrEmpty(p.PaymentMethod) ? "UNKNOWN" : p.PaymentMethod)
            .ToDictionary(g => g.Key, g => g.Sum(RevenueOf));
        var revenueByCategory = await ComputeRevenueByCategoryAsync(invoices, monthPayments, feeRatioByInvoice);

        // ── Costs ────────────────────────────────────────────────────────────
        var monthExpenses = await GetExpensesAsync(month, year);
        // Pool-funded expenses (MARKETING / SAVINGS FundSource) are NOT part of
        // this month's operating FixedExpenses — they draw from the cumulative
        // reserve pool balance instead. Only OPERATIONS (and legacy null/empty)
        // expenses count against the monthly P&L.
        var operationsExpenses = monthExpenses
            .Where(e => string.IsNullOrEmpty(e.FundSource) || e.FundSource == "OPERATIONS")
            .ToList();
        // Break salaries (from the Salaries editor) out of fixed expenses so the
        // washout shows them on their own line — same as the studio's P&L. They
        // stay part of total costs; only the display grouping changes.
        var totalSalaries = operationsExpenses
            .Where(e => e.SalaryForStaffId != null)
            .Sum(e => e.Amount);
        var totalFixed = operationsExpenses.Sum(e => e.Amount) - totalSalaries;

        // ── P2-S08: Stripe routing decision ────────────────────────
        // When OWNER_ROUTED, the studio chooses one owner's bank to absorb Stripe
        // fees. The sheet semantics: pool is computed against gross (fees un-deducted
        // from FixedExpenses), then the full fee is deducted from the chosen owner's
        // distribution. Net effect: every owner gets a tiny equity bump from the
        // bigger pool, the chosen owner's bump is offset by the full fee.
        var routing = await ResolveStripeRoutingAsync(monthExpenses);
        if (routing.IsRouted)
        {
            totalFixed -= routing.FeeAmount;
        }

        var allCapital = await _capital.Find(c => c.PurchaseDate <= end).ToListAsync();
        decimal totalDepreciation = 0;
        foreach (var cap in allCapital)
        {
            var monthsSince = ((year - cap.PurchaseDate.Year) * 12) + month - cap.PurchaseDate.Month;
            if (monthsSince >= 0 && monthsSince < cap.DepreciationMonths)
            {
                totalDepreciation += cap.MonthlyDepreciationAmount;
            }
        }

        // ── Auto-trigger payroll calculation ────────────────────────────────
        // Previously, the admin had to manually run payroll BEFORE computing the
        // washout. Now we automatically calculate payroll for the month so that
        // the PayrollRun is guaranteed to exist with fresh data.
        await _payrollService.CalculatePayrollAsync(start, end);

        var monthPayrolls = await _payrolls.Find(p => p.PeriodEnd >= start && p.PeriodEnd <= end).ToListAsync();
        // Always runs — it also carries the shift-based attendance commission,
        // which the new per-staff KPI system has no equivalent for. The KPI-bonus
        // half of what this computes is zeroed internally from
        // StaffKpiService.ReceptionEarliestMonth onward (see that method), so the
        // new system's StaffKpiBonusAmount is never doubled up with it.
        await _receptionistKpi.ApplyReceptionistCompToPayablesAsync(year, month);
        // Remove pay for anyone not yet employed this month BEFORE totals are summed.
        await PruneNotYetEmployedPayablesAsync(year, month);

        var instructorPayroll = monthPayrolls.Sum(p => p.TotalPayroll);
        var receptionistPayroll = await ComputeReceptionistPayrollCostAsync(year, month);
        var totalPayroll = instructorPayroll + receptionistPayroll;

        var totalNetBeforeAllocations = totalSales - totalPayroll - totalFixed - totalSalaries - totalDepreciation;

        // ── Allocation split (P2-S01) ───────────────────────────────────────
        var (mktPct, savPct, ownPct) = await _settings.GetEffectiveAllocationAsync(year, month);
        // When net is negative there is no profit to allocate to marketing or savings;
        // the entire shortfall falls on the owners pool.
        decimal marketingAllocation, savingsAllocation, ownersPool;
        if (totalNetBeforeAllocations < 0)
        {
            marketingAllocation = 0m;
            savingsAllocation = 0m;
            ownersPool = totalNetBeforeAllocations;
        }
        else
        {
            marketingAllocation = SafeMultiplyPct(totalNetBeforeAllocations, mktPct);
            savingsAllocation = SafeMultiplyPct(totalNetBeforeAllocations, savPct);
            ownersPool = SafeMultiplyPct(totalNetBeforeAllocations, ownPct);
        }

        // ── Persist washout ──────────────────────────────────────────────────
        var washout = new MonthlyWashout
        {
            // ObjectId-bound; must be either null (let driver generate) or a 24-char hex string.
            // String.Empty fails the BsonRepresentation parse.
            Id = existing?.Id,
            Month = month,
            Year = year,
            TotalSalesRevenue = totalSales,
            TotalEarnedRevenue = totalSales,
            TotalPayroll = totalPayroll,
            TotalFixedExpenses = totalFixed,
            TotalSalaries = totalSalaries,
            TotalCapitalDepreciation = totalDepreciation,
            TotalNetBeforeAllocations = totalNetBeforeAllocations,
            MarketingAllocation = marketingAllocation,
            SavingsAllocation = savingsAllocation,
            OwnersPool = ownersPool,
            MarketingPercentageApplied = mktPct,
            SavingsPercentageApplied = savPct,
            OwnersPercentageApplied = ownPct,
            RevenueByCategory = revenueByCategory,
            RevenueByMethod = revenueByMethod,
            NetIncome = totalNetBeforeAllocations, // backward-compat: pre-S03 callers expect this
            Locked = existing?.Locked ?? false,
            CalculatedAt = DateTime.UtcNow,
            CreatedAt = existing?.CreatedAt ?? DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };

        // Insert vs replace explicitly — ReplaceOneAsync with IsUpsert=true and a null/empty
        // Id ends up sending _id:null literally, which collides on the second compute.
        if (existing is null)
        {
            await _washouts.InsertOneAsync(washout);
        }
        else
        {
            await _washouts.ReplaceOneAsync(
                w => w.Id == existing.Id,
                washout);
        }

        // ── Owner distributions: equity → payroll → loan → reimbursement → bonus passes ─
        // Each pass is idempotent and re-derives from its source-of-truth (roster,
        // PayrollRuns, OwnerLoanPayments, settled Expenses, Bonuses) so a recompute
        // reflects edits with no manual cleanup. The order matters: every adjustment
        // composes onto the equity allocation, then TotalPayable is finalised.
        await EmitOwnerDistributionsAsync(washout, routing);
        await RemoveUnpaidStaffRowsForOwnersAsync(washout);
        await ApplyPayrollToPayablesAsync(washout, monthPayrolls);
        await ApplyMonthlySalariesToPayablesAsync(washout);
        await ApplyLoanAdjustmentsAsync(washout);
        await ApplyReimbursementsAsync(washout);
        await ApplyBonusesAsync(washout);
        await ApplyPartnerPayoutsAsync(washout);
        await _staffKpi.ApplyKpiBonusToPayablesAsync(washout.Year, washout.Month);
        await NormalisePayableBalancesAsync(washout);

        return washout;
    }

    /// <summary>
    /// Resolves <see cref="GlobalSettings.StripeRoutingMode"/> + the chosen owner's
    /// staff id + this month's Stripe-fee total into a single value passed down
    /// to <see cref="EmitOwnerDistributionsAsync"/>. Centralised here so the cost
    /// computation and per-owner emission both see the same routing decision.
    /// </summary>
    private async Task<StripeRoutingContext> ResolveStripeRoutingAsync(IEnumerable<Expense> monthExpenses)
    {
        var settings = await _settings.GetAsync();
        if (settings.StripeRoutingMode != StripeRoutingModes.OwnerRouted)
        {
            return StripeRoutingContext.NotRouted;
        }
        var feeAmount = monthExpenses
            .Where(e => string.Equals(e.Category, StripeRoutingModes.FeeExpenseCategory, StringComparison.OrdinalIgnoreCase))
            .Sum(e => e.Amount);
        var routedOwner = await _ownerProfiles
            .Find(p => p.ReceivesStripePayouts == true && p.IsActiveOwner == true)
            .FirstOrDefaultAsync();
        if (routedOwner is null)
        {
            // Defensive: settings allowed OWNER_ROUTED but the owner roster has
            // since been edited. Fall back to company-account behaviour rather
            // than crashing the washout.
            return StripeRoutingContext.NotRouted;
        }
        return new StripeRoutingContext(true, routedOwner.StaffId, feeAmount);
    }

    /// <summary>Internal value passed from cost-computation into per-owner distribution emission.</summary>
    private readonly record struct StripeRoutingContext(bool IsRouted, string? RoutedOwnerStaffId, decimal FeeAmount)
    {
        public static readonly StripeRoutingContext NotRouted = new(false, null, 0);
    }

    private async Task<decimal> ComputeReceptionistPayrollCostAsync(int year, int month)
    {
        var receptionistNames = (await _staffCollection
                .Find(s => s.Role == "RECEPTIONIST")
                .Project(s => s.Name)
                .ToListAsync())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var monthRows = await _staffPayables
            .Find(x => x.Year == year && x.Month == month)
            .ToListAsync();

        return monthRows
            .Where(row =>
                receptionistNames.Contains(row.StaffName.Trim()) ||
                row.ReceptionistAttendanceCommissionAmount != 0m ||
                row.ReceptionistKpiBonusAmount != 0m)
            // Only the receptionist's commission + bonus belong to "payroll" here.
            // Their SALARY is already captured in totalSalaries (the salary-tagged
            // expense from the Monthly Salaries editor, which also populates
            // row.SalaryAmount). Including SalaryAmount again would double-count the
            // receptionist's salary — inflating payroll and dropping Net by that
            // amount on any recompute where the payable already carries the salary.
            .Sum(row => row.CommissionAmount + row.BonusAmount);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    /// <summary>
    /// The share of a collected amount that is the online (Stripe) pass-through fee,
    /// NOT studio revenue: <c>OnlineFeeAmount / TotalNet</c>, clamped to <c>[0,1]</c>.
    /// Mirrors <c>AnalyticsService.OnlineFeeRatio</c> exactly (that copy is private) so
    /// the washout / P&L nets the fee out of revenue identically to the dashboard. The
    /// fee itself is still stored + printed on the invoice — only revenue excludes it.
    /// </summary>
    private static decimal OnlineFeeRatio(decimal onlineFeeAmount, decimal totalNet) =>
        totalNet > 0m ? Math.Clamp(onlineFeeAmount / totalNet, 0m, 1m) : 0m;

    /// <summary>
    /// Groups invoice-line totals by the line's product Type (e.g. <c>"PACKAGE"</c>).
    /// Lines with no resolvable product roll up under <c>"UNCATEGORISED"</c> rather
    /// than silently disappearing — visibility wins over neatness here.
    /// </summary>
    private async Task<Dictionary<string, decimal>> ComputeRevenueByCategoryAsync(
        IEnumerable<Invoice> invoices, List<Payment> monthPayments,
        IReadOnlyDictionary<string, decimal> feeRatioByInvoice)
    {
        // Cash-basis: attribute each invoice's ACTUALLY-PAID amount (this period) to
        // its product categories, in proportion to each line's share of the invoice.
        // Invoices with no payment in the period contribute nothing.
        // Net the online (Stripe) fee out of each invoice's paid total before it is
        // apportioned across product categories, so category revenue matches
        // TotalSalesRevenue and the dashboard — identical netting to the caller.
        var paidByInvoice = monthPayments
            .GroupBy(p => p.InvoiceId)
            .ToDictionary(
                g => g.Key,
                g => g.Sum(p => p.AmountPaid)
                     * (1m - (!string.IsNullOrEmpty(g.Key) && feeRatioByInvoice.TryGetValue(g.Key, out var ratio) ? ratio : 0m)));
        if (paidByInvoice.Count == 0) return new();

        var paidInvoices = invoices
            .Where(i => i.Id != null && paidByInvoice.ContainsKey(i.Id!))
            .ToList();

        var allLines = paidInvoices.SelectMany(i => i.Lines).ToList();
        if (allLines.Count == 0) return new();

        // Lines created after the P5 snapshot rollout carry their own
        // ProductTypeSnapshot. We only need to round-trip to Products for
        // the legacy tail — pre-snapshot lines whose ProductTypeSnapshot is
        // still null. This keeps historical washouts stable even after a
        // product is reclassified (the whole point of the snapshot), while
        // still attributing legacy lines to *something* sensible.
        var legacyProductIds = allLines
            .Where(l => string.IsNullOrWhiteSpace(l.ProductTypeSnapshot)
                     && !string.IsNullOrWhiteSpace(l.ProductId))
            .Select(l => l.ProductId)
            .Distinct()
            .ToList();
        var legacyTypeById = legacyProductIds.Count == 0
            ? new Dictionary<string, string>()
            : (await _products.Find(p => legacyProductIds.Contains(p.Id)).ToListAsync())
                .ToDictionary(p => p.Id!, p => p.Type ?? "UNCATEGORISED");

        string TypeOf(InvoiceLine l) =>
            !string.IsNullOrWhiteSpace(l.ProductTypeSnapshot)
                ? l.ProductTypeSnapshot!
                : legacyTypeById.GetValueOrDefault(l.ProductId ?? string.Empty, "UNCATEGORISED");

        var result = new Dictionary<string, decimal>();
        foreach (var inv in paidInvoices)
        {
            var paid = paidByInvoice[inv.Id!];
            if (paid == 0m || inv.Lines.Count == 0) continue;
            var lineSum = inv.Lines.Sum(l => l.LineTotal);
            foreach (var l in inv.Lines)
            {
                // Split the actually-paid amount across categories by each line's
                // share (any fee/tax on top of line totals is spread proportionally).
                var share = lineSum > 0 ? l.LineTotal / lineSum : 1m / inv.Lines.Count;
                var cat = TypeOf(l);
                result[cat] = result.GetValueOrDefault(cat) + Math.Round(paid * share);
            }
        }
        return result;
    }

    // ComputeRevenueByMethodAsync was inlined into RecomputeWashout when revenue
    // moved to cash-basis — the period payments are now fetched once and reused for
    // totalSales, the per-method split, and the per-category allocation.

    /// <summary>
    /// Generates / refreshes <see cref="OwnerDistribution"/> rows for the month.
    /// Strategy: snapshot the current owner roster + their equity %; emit one row
    /// per <c>IsActiveOwner=true</c> owner; replace any existing row for the
    /// (Year, Month, OwnerStaffId) tuple. Distributions for owners who are no
    /// longer active are deleted (their PaidStatus shouldn't be revived if the
    /// admin re-runs the washout for a historical month).
    /// </summary>
    /// <summary>
    /// P2-S09 pass: bridges the frozen <see cref="PayrollRun"/> instructor results
    /// into individual payable rows so they appear on the washout "Total Payable
    /// per Payee" table and the dashboard payroll-estimate KPI.
    /// <list type="bullet">
    ///   <item><b>Owner-instructors</b> → sets <c>SalaryAmount</c> + <c>CommissionAmount</c>
    ///     on the existing <see cref="OwnerDistribution"/> row and adjusts <c>TotalPayable</c>.</item>
    ///   <item><b>Non-owner instructors</b> → upserts a <see cref="StaffPayable"/> row with
    ///     salary + commission breakdown.</item>
    /// </list>
    /// Idempotent: fully re-derived from <c>PayrollRun.Results</c> on every recompute.
    /// Runs after <see cref="EmitOwnerDistributionsAsync"/> (needs existing distribution
    /// rows) and before reimbursement/bonus passes (which compose onto the rows we create).
    /// </summary>
    private async Task ApplyPayrollToPayablesAsync(MonthlyWashout washout, List<PayrollRun> monthPayrolls)
    {
        // ── 1. Flatten instructor results from all payroll runs in the month ──
        // In practice there's exactly one PayrollRun per month (enforced by a
        // unique index), but the code handles N-runs defensively.
        var allResults = monthPayrolls.SelectMany(p => p.Results).ToList();
        if (allResults.Count == 0) return;

        // ── 2. Resolve the active owner roster to route owner-instructors ─────
        var roster = await _owners.ListAsync();
        var ownerByStaffId = roster
            .Where(o => o.IsActiveOwner)
            .ToDictionary(o => o.StaffId, o => o);

        // ── 3. Split results into owner vs non-owner buckets ──────────────────
        var ownerResults = new List<InstructorPayrollResult>();
        var staffResults = new List<InstructorPayrollResult>();
        foreach (var r in allResults)
        {
            if (ownerByStaffId.ContainsKey(r.InstructorId))
                ownerResults.Add(r);
            else
                staffResults.Add(r);
        }

        // ── 4. Apply owner-instructor pay to OwnerDistribution rows ───────────
        foreach (var r in ownerResults)
        {
            var dist = await _distributions
                .Find(d => d.Year == washout.Year
                         && d.Month == washout.Month
                         && d.OwnerStaffId == r.InstructorId)
                .FirstOrDefaultAsync();
            if (dist is null) continue;

            var salary = r.BaseSalaryAmount;
            var commission = r.TotalPay - r.BaseSalaryAmount; // group + private earnings

            // Remove any prior salary/commission contribution from TotalPayable
            // before applying the fresh values (idempotent recompute safety).
            dist.TotalPayable -= dist.SalaryAmount + dist.CommissionAmount;
            dist.SalaryAmount = salary;
            dist.CommissionAmount = commission;
            dist.TotalPayable += salary + commission;
            dist.UpdatedAt = DateTime.UtcNow;
            await _distributions.ReplaceOneAsync(d => d.Id == dist.Id, dist);
        }

        // ── 5. Upsert StaffPayable rows for non-owner instructors ─────────────
        var existing = await _staffPayables
            .Find(s => s.Year == washout.Year && s.Month == washout.Month)
            .ToListAsync();
        var existingByName = existing
            .ToDictionary(s => s.StaffName.Trim(), s => s, StringComparer.OrdinalIgnoreCase);

        // Group by instructor name (handles the theoretical edge case of an
        // instructor appearing in multiple PayrollRuns in the same month).
        var staffByName = staffResults
            .GroupBy(r => r.InstructorNameSnapshot.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => (salary: g.Sum(r => r.BaseSalaryAmount),
                      commission: g.Sum(r => r.TotalPay - r.BaseSalaryAmount)),
                StringComparer.OrdinalIgnoreCase);

        foreach (var (name, pay) in staffByName)
        {
            existingByName.TryGetValue(name, out var prior);

            var payable = new StaffPayable
            {
                Id = prior?.Id,
                StaffName = name,
                Year = washout.Year,
                Month = washout.Month,
                SalaryAmount = pay.salary,
                ReimbursementAmount = prior?.ReimbursementAmount ?? 0,
                CommissionAmount = pay.commission,
                BonusAmount = prior?.BonusAmount ?? 0,
                TotalPayable = pay.salary
                              + pay.commission
                              + (prior?.ReimbursementAmount ?? 0)
                              + (prior?.BonusAmount ?? 0),
                PaidStatus = prior?.PaidStatus ?? "PENDING",
                PaidAt = prior?.PaidAt,
                CreatedAt = prior?.CreatedAt ?? DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };

            if (prior is null)
                await _staffPayables.InsertOneAsync(payable);
            else
                await _staffPayables.ReplaceOneAsync(s => s.Id == prior.Id, payable);
        }
    }

    /// <summary>
    /// Applies the per-month Salaries (from the Salaries editor) to the "Total
    /// Payable per Payee" rows: sets each payee's salary column and folds it into
    /// their TotalPayable. Owners → their OwnerDistribution row; other staff →
    /// their StaffPayable row (created if they don't otherwise appear this month,
    /// e.g. a salaried instructor who taught no classes). Does not affect washout
    /// totals — those already deduct salaries via TotalSalaries. Idempotent.
    /// </summary>
    /// <summary>
    /// Deletes payable rows for staff hired AFTER this month so a not-yet-employed
    /// person (e.g. a receptionist who started mid-year) stops carrying stale
    /// commission/bonus. Called before the receptionist payroll cost is summed so
    /// their stale pay doesn't leak into the month's totals.
    /// </summary>
    private async Task PruneNotYetEmployedPayablesAsync(int year, int month)
    {
        var monthEnd = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1).AddTicks(-1);
        var notYetEmployed = (await _staffCollection.Find(_ => true).ToListAsync())
            .Where(s => s.EmploymentStartDate.HasValue && s.EmploymentStartDate.Value > monthEnd)
            .Select(s => s.Name.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (notYetEmployed.Count == 0) return;

        var monthPayables = await _staffPayables
            .Find(p => p.Year == year && p.Month == month)
            .ToListAsync();
        foreach (var p in monthPayables.Where(p => notYetEmployed.Contains(p.StaffName.Trim())))
            await _staffPayables.DeleteOneAsync(x => x.Id == p.Id);
    }

    private async Task ApplyMonthlySalariesToPayablesAsync(MonthlyWashout washout)
    {

        // Include every salaried role. Receptionist salary is safe here: the
        // receptionist payroll cost is summed earlier in the washout (from
        // BaseSalary, now 0), so setting the display salary now doesn't
        // double-count — the next recompute resets receptionist payables to
        // base before re-summing.
        var salaries = (await GetMonthlySalariesAsync(washout.Year, washout.Month))
            .Where(s => s.Amount > 0m)
            .ToList();

        var roster = await _owners.ListAsync();
        var ownerStaffIds = roster.Where(o => o.IsActiveOwner).Select(o => o.StaffId).ToHashSet();

        foreach (var s in salaries)
        {
            if (ownerStaffIds.Contains(s.StaffId))
            {
                var dist = await _distributions
                    .Find(d => d.Year == washout.Year && d.Month == washout.Month && d.OwnerStaffId == s.StaffId)
                    .FirstOrDefaultAsync();
                if (dist is null) continue;
                dist.TotalPayable -= dist.SalaryAmount;
                dist.SalaryAmount = s.Amount;
                dist.TotalPayable += s.Amount;
                dist.UpdatedAt = DateTime.UtcNow;
                await _distributions.ReplaceOneAsync(d => d.Id == dist.Id, dist);
            }
            else
            {
                var prior = await _staffPayables
                    .Find(p => p.Year == washout.Year && p.Month == washout.Month
                            && p.StaffName == s.StaffName)
                    .FirstOrDefaultAsync();
                if (prior is not null)
                {
                    prior.TotalPayable -= prior.SalaryAmount;
                    prior.SalaryAmount = s.Amount;
                    prior.TotalPayable += s.Amount;
                    prior.UpdatedAt = DateTime.UtcNow;
                    await _staffPayables.ReplaceOneAsync(p => p.Id == prior.Id, prior);
                }
                else
                {
                    await _staffPayables.InsertOneAsync(new StaffPayable
                    {
                        StaffName = s.StaffName,
                        Year = washout.Year,
                        Month = washout.Month,
                        SalaryAmount = s.Amount,
                        CommissionAmount = 0,
                        BonusAmount = 0,
                        ReimbursementAmount = 0,
                        TotalPayable = s.Amount,
                        PaidStatus = "PENDING",
                        CreatedAt = DateTime.UtcNow,
                        UpdatedAt = DateTime.UtcNow,
                    });
                }
            }
        }
    }

    /// <summary>
    /// Active owners are paid through <see cref="OwnerDistribution"/> only. Someone who
    /// becomes an owner part-way through a month still has the <see cref="StaffPayable"/>
    /// row from an earlier compute, and the later passes all skip owners, so the old
    /// commission would be listed (and could be paid) a second time. Paid rows stay:
    /// they record money that has already gone out.
    /// </summary>
    private async Task RemoveUnpaidStaffRowsForOwnersAsync(MonthlyWashout washout)
    {
        var ownerNames = (await _owners.ListAsync())
            .Where(o => o.IsActiveOwner && !string.IsNullOrWhiteSpace(o.Name))
            .Select(o => o.Name.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (ownerNames.Count == 0) return;

        var unpaid = await _staffPayables
            .Find(p => p.Year == washout.Year && p.Month == washout.Month && p.PaidStatus == "PENDING")
            .ToListAsync();
        var leftovers = unpaid.Where(p => ownerNames.Contains(p.StaffName.Trim())).Select(p => p.Id).ToList();
        if (leftovers.Count == 0) return;

        await _staffPayables.DeleteManyAsync(Builders<StaffPayable>.Filter.In(p => p.Id, leftovers));
    }

    private async Task EmitOwnerDistributionsAsync(MonthlyWashout washout, StripeRoutingContext routing)
    {
        var roster = await _owners.ListAsync();
        var activeOwners = roster.Where(o => o.IsActiveOwner).ToList();

        // Compute pre-existing rows so we preserve the PaidStatus on a re-run.
        var existing = await _distributions
            .Find(d => d.Year == washout.Year && d.Month == washout.Month)
            .ToListAsync();
        var existingByOwner = existing.ToDictionary(d => d.OwnerStaffId, d => d);

        var keepStaffIds = new HashSet<string>();

        foreach (var owner in activeOwners)
        {
            var equityShare = owner.EquitySharePercentage;
            var allocation = SafeMultiplyPct(washout.OwnersPool, equityShare);

            var prior = existingByOwner.GetValueOrDefault(owner.StaffId);

            // P2-S08: Stripe routing — if this owner is the chosen Stripe payee,
            // their StripeDeduction is the full month's fee total. Re-derived
            // from settings every recompute (do not carry forward `prior.StripeDeduction`).
            var stripeDeduction = (routing.IsRouted && routing.RoutedOwnerStaffId == owner.StaffId)
                ? routing.FeeAmount
                : 0m;

            // Sum the placeholder fields into TotalPayable. LoanAdjustment,
            // ReimbursementAmount, BonusAmount, SalaryAmount and CommissionAmount
            // are all re-derived in subsequent passes — do NOT carry them forward
            // from `prior` here, or rolled-back source rows would still leave
            // residue on a recompute.
            var totalPayable =
                allocation
                - stripeDeduction;

            var dist = new OwnerDistribution
            {
                Id = prior?.Id,
                OwnerStaffId = owner.StaffId,
                Year = washout.Year,
                Month = washout.Month,
                OwnersPoolAmount = washout.OwnersPool,
                EquityShareAtTime = equityShare,
                AllocationShare = allocation,
                SalaryAmount = 0,           // populated by ApplyPayrollToPayablesAsync below
                StripeDeduction = stripeDeduction,
                ReimbursementAmount = 0,    // populated by ApplyReimbursementsAsync below
                CommissionAmount = 0,       // populated by ApplyPayrollToPayablesAsync below
                BonusAmount = 0,            // populated by ApplyBonusesAsync below
                LoanAdjustment = 0,         // populated by ApplyLoanAdjustmentsAsync below
                TotalPayable = totalPayable,
                // Preserve admin's "Mark paid" decision across recomputes.
                PaidStatus = prior?.PaidStatus ?? "PENDING",
                PaidAt = prior?.PaidAt,
                CreatedAt = prior?.CreatedAt ?? DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };

            if (prior is null)
            {
                await _distributions.InsertOneAsync(dist);
            }
            else
            {
                await _distributions.ReplaceOneAsync(d => d.Id == prior.Id, dist);
            }

            keepStaffIds.Add(owner.StaffId);
        }

        // Drop rows for owners who are no longer active. Without this, an
        // admin who deactivates an owner and re-runs the washout would still
        // see the stale row for that owner in the listing.
        var toRemove = existing.Where(d => !keepStaffIds.Contains(d.OwnerStaffId)).ToList();
        foreach (var stale in toRemove)
        {
            await _distributions.DeleteOneAsync(d => d.Id == stale.Id);
        }
    }

    /// <summary>
    /// Second pass: applies inter-owner loan repayments (P2-S04) to the just-emitted
    /// distributions. For each <see cref="OwnerLoanPayment"/> tagged for this month,
    /// the lender's <c>LoanAdjustment</c> increases by the amount (they're being
    /// repaid) and the borrower's decreases by the same (they're paying back the
    /// principal out of their distribution share).
    ///
    /// <para>
    /// Re-derived from the ledger on every compute — a payment that was deleted
    /// from the ledger between recomputes leaves no residue on the distribution
    /// (vs. carrying <c>prior.LoanAdjustment</c> forward, which would).
    /// </para>
    /// </summary>
    private async Task ApplyLoanAdjustmentsAsync(MonthlyWashout washout)
    {
        var monthPayments = await _loans.ListPaymentsForMonthAsync(washout.Year, washout.Month);
        if (monthPayments.Count == 0) return;

        // Resolve each payment's loan once — N small (≤ 2-3 active loans expected).
        var loanIds = monthPayments.Select(p => p.LoanId).Distinct().ToList();
        var loans = new List<OwnerLoan>();
        foreach (var id in loanIds)
        {
            var loan = await _loans.GetAsync(id);
            if (loan is not null) loans.Add(loan);
        }
        var loanById = loans.ToDictionary(l => l.Id!, l => l);

        // Aggregate net delta per StaffId across all payments this month so we touch
        // each distribution row at most once.
        var deltaByStaff = new Dictionary<string, decimal>();
        foreach (var p in monthPayments)
        {
            if (!loanById.TryGetValue(p.LoanId, out var loan)) continue;
            deltaByStaff.TryGetValue(loan.LenderStaffId, out var lenderPrev);
            deltaByStaff[loan.LenderStaffId] = lenderPrev + p.Amount;
            deltaByStaff.TryGetValue(loan.BorrowerStaffId, out var borrowerPrev);
            deltaByStaff[loan.BorrowerStaffId] = borrowerPrev - p.Amount;
        }

        // Apply to each affected distribution. We only touch existing rows — if a
        // payment references an owner who isn't active this month, we skip silently
        // (the admin can deactivate an owner and the historical loan ledger remains
        // intact, but no LoanAdjustment is recorded against a row that doesn't exist).
        foreach (var (staffId, delta) in deltaByStaff)
        {
            var dist = await _distributions
                .Find(d => d.Year == washout.Year && d.Month == washout.Month && d.OwnerStaffId == staffId)
                .FirstOrDefaultAsync();
            if (dist is null) continue;

            dist.LoanAdjustment = delta;
            // Recompute TotalPayable to reflect the loan delta (the equity-pass total
            // had LoanAdjustment=0; we add it in here to keep the formula consistent).
            dist.TotalPayable += delta;
            dist.UpdatedAt = DateTime.UtcNow;

            await _distributions.ReplaceOneAsync(d => d.Id == dist.Id, dist);
        }
    }

    /// <summary>
    /// Third pass (P2-S05): applies settled reimbursements to the just-emitted
    /// distributions. For each settled <see cref="Expense"/> tagged for this
    /// washout's (Year, Month):
    /// <list type="bullet">
    ///   <item>If the expense's <c>StaffName</c> matches an active owner (case-insensitive),
    ///         the amount lands on that owner's <see cref="OwnerDistribution.ReimbursementAmount"/>.</item>
    ///   <item>Otherwise it lands on a (Year, Month, StaffName) <see cref="StaffPayable"/>
    ///         row, which is upserted with <c>ReimbursementAmount = sum</c>.</item>
    /// </list>
    /// <para>
    /// Idempotent: re-derived from the settled-expense set every recompute. A
    /// settle that's reversed (expense un-marked) drops cleanly out of the
    /// total. Stale <c>StaffPayable</c> rows whose only contribution was a
    /// reimbursement that no longer exists are pruned at the end.
    /// </para>
    /// </summary>
    private async Task ApplyReimbursementsAsync(MonthlyWashout washout)
    {
        // ── 1. Pull settled expenses tagged for this (Year, Month) ────────
        var settled = await _expenses.Find(
            Builders<Expense>.Filter.And(
                Builders<Expense>.Filter.Eq(e => e.PaidBy, "STAFF"),
                Builders<Expense>.Filter.Eq(e => e.ReimbursementSettled, true),
                Builders<Expense>.Filter.Eq(e => e.SettledForYear, washout.Year),
                Builders<Expense>.Filter.Eq(e => e.SettledForMonth, washout.Month)))
            .ToListAsync();

        // ── 2. Resolve owner roster (snapshot-first, live-fallback) ───────
        // Most rows carry their settle-time snapshot of recipient-type; only
        // legacy rows (pre-P5) need the live-roster fallback.
        var roster = await _owners.ListAsync();
        var ownerByName = roster
            .Where(o => o.IsActiveOwner && !string.IsNullOrWhiteSpace(o.Name))
            .ToDictionary(o => o.Name.Trim(), o => o, StringComparer.OrdinalIgnoreCase);

        // ── 3. Bucket each expense to (target-channel, target-key) ────────
        // For OWNER rows we key on OwnerStaffId (from snapshot, falling back
        // to the roster lookup). For STAFF rows we key on canonical staff name.
        var ownerSums = new Dictionary<string, decimal>();   // ownerStaffId → amount
        var staffSums = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase); // staffName → amount

        foreach (var e in settled)
        {
            var name = e.StaffName?.Trim();
            if (string.IsNullOrWhiteSpace(name)) continue;

            // Prefer snapshot; fall back to live roster ONLY when snapshot absent.
            string? ownerStaffId = e.SettledAsRecipientType switch
            {
                "OWNER" => e.SettledAsOwnerStaffId,
                "STAFF" => null,
                _ => ownerByName.TryGetValue(name, out var owner) ? owner.StaffId : null,
            };

            if (!string.IsNullOrWhiteSpace(ownerStaffId))
            {
                ownerSums.TryGetValue(ownerStaffId!, out var prior);
                ownerSums[ownerStaffId!] = prior + e.Amount;
            }
            else
            {
                staffSums.TryGetValue(name, out var prior);
                staffSums[name] = prior + e.Amount;
            }
        }

        // ── 4. Apply to OwnerDistribution rows ────────────────────────────
        foreach (var (ownerStaffId, amount) in ownerSums)
        {
            var dist = await _distributions
                .Find(d => d.Year == washout.Year
                        && d.Month == washout.Month
                        && d.OwnerStaffId == ownerStaffId)
                .FirstOrDefaultAsync();
            if (dist is null) continue;
            dist.ReimbursementAmount = amount;
            dist.TotalPayable += amount;
            dist.UpdatedAt = DateTime.UtcNow;
            await _distributions.ReplaceOneAsync(d => d.Id == dist.Id, dist);
        }

        // ── 5. Upsert StaffPayable rows for the non-owner remainder ───────
        var existingPayables = await _staffPayables
            .Find(s => s.Year == washout.Year && s.Month == washout.Month)
            .ToListAsync();
        var existingByName = existingPayables
            .ToDictionary(s => s.StaffName.Trim(), s => s, StringComparer.OrdinalIgnoreCase);

        var keepNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (name, amount) in staffSums)
        {
            existingByName.TryGetValue(name, out var prior);

            var payable = new StaffPayable
            {
                Id = prior?.Id,
                StaffName = name,
                Year = washout.Year,
                Month = washout.Month,
                SalaryAmount = prior?.SalaryAmount ?? 0,        // populated by P2-S09
                ReimbursementAmount = amount,
                CommissionAmount = prior?.CommissionAmount ?? 0, // populated by P2-S10
                BonusAmount = prior?.BonusAmount ?? 0,           // populated by P2-S06
                TotalPayable = (prior?.SalaryAmount ?? 0)
                              + amount
                              + (prior?.CommissionAmount ?? 0)
                              + (prior?.BonusAmount ?? 0),
                PaidStatus = prior?.PaidStatus ?? "PENDING",
                PaidAt = prior?.PaidAt,
                CreatedAt = prior?.CreatedAt ?? DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };

            if (prior is null)
                await _staffPayables.InsertOneAsync(payable);
            else
                await _staffPayables.ReplaceOneAsync(s => s.Id == prior.Id, payable);

            keepNames.Add(name);
        }

        // ── 6. Prune stale rows ───────────────────────────────────────────
        // A row whose ONLY contribution was a reimbursement that's now rolled
        // back (expense unsettled, or staff name corrected) becomes a zeroed
        // ghost. Drop it. We DO preserve rows with non-zero salary/commission/
        // bonus — those land via future slices and aren't ours to discard.
        foreach (var stale in existingPayables)
        {
            if (keepNames.Contains(stale.StaffName)) continue;
            var hasOtherSignal = stale.SalaryAmount > 0
                              || stale.CommissionAmount > 0
                              || stale.BonusAmount > 0;
            if (hasOtherSignal)
            {
                // Just zero out the reimbursement and re-finalise.
                stale.ReimbursementAmount = 0;
                stale.TotalPayable = stale.SalaryAmount + stale.CommissionAmount + stale.BonusAmount;
                stale.UpdatedAt = DateTime.UtcNow;
                await _staffPayables.ReplaceOneAsync(s => s.Id == stale.Id, stale);
            }
            else
            {
                await _staffPayables.DeleteOneAsync(s => s.Id == stale.Id);
            }
        }
    }

    // ----- P2-S06: Bonus / ad-hoc payout -----------------------------------

    public async Task<Bonus> RecordBonusAsync(Bonus bonus)
    {
        if (bonus.Amount <= 0)
            throw new InvalidOperationException("Bonus amount must be greater than 0.");
        if (bonus.Month < 1 || bonus.Month > 12)
            throw new InvalidOperationException("Month must be between 1 and 12.");
        if (string.IsNullOrWhiteSpace(bonus.RecipientStaffName))
            throw new InvalidOperationException("Recipient name is required.");

        bonus.RecipientStaffName = bonus.RecipientStaffName.Trim();
        bonus.PaidStatus = "PENDING";
        bonus.AuthorisedAt = DateTime.UtcNow;

        // Bonuses are tied to a specific (Year, Month) on the bonus row —
        // refuse to write one into a locked month.
        await AssertMonthNotLockedAsync(bonus.Year, bonus.Month);

        await _bonuses.InsertOneAsync(bonus);

        // P4-S04 — audit bonus creation.
        await _audit.LogAsync(
            action: "BONUS_AWARDED",
            entityType: "Bonus",
            entityId: bonus.Id!,
            entityLabel: bonus.RecipientStaffName,
            after: new { bonus.RecipientStaffName, bonus.Amount, bonus.Year, bonus.Month, bonus.Reason });

        return bonus;
    }

    public async Task<IReadOnlyList<Bonus>> ListBonusesByMonthAsync(int month, int year)
    {
        return await _bonuses
            .Find(b => b.Year == year && b.Month == month)
            .SortByDescending(b => b.AuthorisedAt)
            .ToListAsync();
    }

    public async Task<Bonus> MarkBonusPaidAsync(string bonusId)
    {
        var update = Builders<Bonus>.Update
            .Set(b => b.PaidStatus, "PAID")
            .Set(b => b.PaidAt, DateTime.UtcNow);
        var result = await _bonuses.FindOneAndUpdateAsync(
            b => b.Id == bonusId,
            update,
            new FindOneAndUpdateOptions<Bonus> { ReturnDocument = ReturnDocument.After });
        if (result is null)
            throw new InvalidOperationException("Bonus not found.");

        // P4-S04 — audit paid transition.
        await _audit.LogAsync(
            action: "BONUS_PAID",
            entityType: "Bonus",
            entityId: bonusId,
            entityLabel: result.RecipientStaffName,
            before: new { PaidStatus = "PENDING" },
            after: new { PaidStatus = "PAID", result.PaidAt });

        return result;
    }

    public async Task DeleteBonusAsync(string bonusId)
    {
        var bonus = await _bonuses.Find(b => b.Id == bonusId).FirstOrDefaultAsync();
        var result = await _bonuses.DeleteOneAsync(b => b.Id == bonusId);
        if (result.DeletedCount == 0)
            throw new InvalidOperationException("Bonus not found.");

        // P4-S04 — audit deletion. `bonus` will be non-null here because the
        // DeleteOne above succeeded; the null-check is defensive.
        if (bonus is not null)
        {
            await _audit.LogAsync(
                action: "DELETE",
                entityType: "Bonus",
                entityId: bonusId,
                entityLabel: bonus.RecipientStaffName,
                before: new { bonus.RecipientStaffName, bonus.Amount, bonus.Year, bonus.Month, bonus.Reason });
        }
    }

    /// <summary>
    /// Fourth pass (P2-S06): applies recorded bonuses to the just-emitted
    /// distributions. Routing parallels the reimbursement pass:
    /// <list type="bullet">
    ///   <item>Owner-named recipient → <see cref="OwnerDistribution.BonusAmount"/>.</item>
    ///   <item>Non-owner recipient → <see cref="StaffPayable.BonusAmount"/> (upsert).</item>
    /// </list>
    /// <para>
    /// Idempotent: re-derived from the <c>Bonus</c> collection every recompute.
    /// A deleted bonus drops cleanly out of the total. This pass also owns
    /// final stale-row pruning for <see cref="StaffPayable"/>: it runs *after*
    /// the reimbursement pass, so by the time we evaluate "does this row have
    /// any signal?", both reimbursement and bonus values reflect current truth.
    /// </para>
    /// </summary>
    private async Task ApplyBonusesAsync(MonthlyWashout washout)
    {
        // ── 1. Aggregate bonuses by canonical recipient name ──────────────
        var bonuses = await _bonuses
            .Find(b => b.Year == washout.Year && b.Month == washout.Month)
            .ToListAsync();
        var sumByRecipient = bonuses
            .Where(b => !string.IsNullOrWhiteSpace(b.RecipientStaffName))
            .GroupBy(b => b.RecipientStaffName.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(b => b.Amount), StringComparer.OrdinalIgnoreCase);

        // ── 2. Resolve owner-named recipients ─────────────────────────────
        var roster = await _owners.ListAsync();
        var ownerByName = roster
            .Where(o => o.IsActiveOwner && !string.IsNullOrWhiteSpace(o.Name))
            .ToDictionary(o => o.Name.Trim(), o => o, StringComparer.OrdinalIgnoreCase);

        // ── 3. Apply to OwnerDistribution rows ────────────────────────────
        foreach (var (name, amount) in sumByRecipient)
        {
            if (!ownerByName.TryGetValue(name, out var owner)) continue;
            var dist = await _distributions
                .Find(d => d.Year == washout.Year
                        && d.Month == washout.Month
                        && d.OwnerStaffId == owner.StaffId)
                .FirstOrDefaultAsync();
            if (dist is null) continue;
            dist.TotalPayable -= dist.BonusAmount;
            dist.BonusAmount = dist.StaffKpiBonusAmount + amount;
            dist.TotalPayable += dist.BonusAmount;
            dist.UpdatedAt = DateTime.UtcNow;
            await _distributions.ReplaceOneAsync(d => d.Id == dist.Id, dist);
        }

        // ── 4. Apply to StaffPayable rows for non-owner recipients ────────
        // Read the current StaffPayable set AFTER the reimbursement pass so
        // upserts merge cleanly (rather than racing them).
        var existing = await _staffPayables
            .Find(s => s.Year == washout.Year && s.Month == washout.Month)
            .ToListAsync();
        var existingByName = existing
            .ToDictionary(s => s.StaffName.Trim(), s => s, StringComparer.OrdinalIgnoreCase);

        var bonusKeepNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (name, amount) in sumByRecipient)
        {
            if (ownerByName.ContainsKey(name)) continue; // already handled in step 3

            existingByName.TryGetValue(name, out var prior);
            var receptionistBonus = prior?.ReceptionistKpiBonusAmount ?? 0m;
            var staffKpiBonus = prior?.StaffKpiBonusAmount ?? 0m;
            var payable = new StaffPayable
            {
                Id = prior?.Id,
                StaffName = name,
                Year = washout.Year,
                Month = washout.Month,
                SalaryAmount = prior?.SalaryAmount ?? 0,
                ReimbursementAmount = prior?.ReimbursementAmount ?? 0,
                CommissionAmount = prior?.CommissionAmount ?? 0,
                BonusAmount = receptionistBonus + staffKpiBonus + amount,
                ReceptionistAttendanceCommissionAmount = prior?.ReceptionistAttendanceCommissionAmount ?? 0m,
                ReceptionistKpiBonusAmount = receptionistBonus,
                StaffKpiBonusAmount = staffKpiBonus,
                TotalPayable = (prior?.SalaryAmount ?? 0)
                              + (prior?.ReimbursementAmount ?? 0)
                              + (prior?.CommissionAmount ?? 0)
                              + receptionistBonus
                              + staffKpiBonus
                              + amount,
                PaidStatus = prior?.PaidStatus ?? "PENDING",
                PaidAt = prior?.PaidAt,
                CreatedAt = prior?.CreatedAt ?? DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };

            if (prior is null)
                await _staffPayables.InsertOneAsync(payable);
            else
                await _staffPayables.ReplaceOneAsync(s => s.Id == prior.Id, payable);

            bonusKeepNames.Add(name);
        }

        // ── 5. Final stale-row pruning ────────────────────────────────────
        // Re-read because step 4 may have just inserted new rows. For each row
        // where BonusAmount > 0 but the recipient is no longer in the bonus set
        // (= bonus deleted between recomputes), zero it out. Then drop any row
        // whose Salary + Reimbursement + Commission + Bonus all sum to 0.
        var finalSet = await _staffPayables
            .Find(s => s.Year == washout.Year && s.Month == washout.Month)
            .ToListAsync();

        foreach (var row in finalSet)
        {
            var key = row.StaffName.Trim();
            var adHocBonus = sumByRecipient.GetValueOrDefault(key, 0m);
            var receptionistBonus = row.ReceptionistKpiBonusAmount;
            var expectedBonusTotal = receptionistBonus + row.StaffKpiBonusAmount + adHocBonus;

            if (row.BonusAmount != expectedBonusTotal)
            {
                row.BonusAmount = expectedBonusTotal;
                row.TotalPayable = row.SalaryAmount + row.ReimbursementAmount
                                 + row.CommissionAmount
                                 + row.BonusAmount;
                row.UpdatedAt = DateTime.UtcNow;
                await _staffPayables.ReplaceOneAsync(s => s.Id == row.Id, row);
            }

            // Compute the post-update total (avoid stale view if we just wrote).
            var total = row.SalaryAmount + row.ReimbursementAmount + row.CommissionAmount + expectedBonusTotal;
            if (total <= 0)
            {
                await _staffPayables.DeleteOneAsync(s => s.Id == row.Id);
            }
        }
    }

    /// <summary>
    /// Decimal-safe percentage multiply: <c>amount * pct / 100</c>. Centralised
    /// so the same rounding policy applies everywhere (we round at display time,
    /// not at compute time, to avoid compounding error across distributions).
    /// </summary>
    private static decimal SafeMultiplyPct(decimal amount, decimal pct)
        => amount * pct / 100m;

    // ----- P2-S07: Total Payable per Payee view ------------------------------

    public async Task<MonthlyWashout?> SetWashoutLockAsync(int month, int year, bool locked)
    {
        var update = Builders<MonthlyWashout>.Update
            .Set(w => w.Locked, locked)
            .Set(w => w.UpdatedAt, DateTime.UtcNow);
        var result = await _washouts.FindOneAndUpdateAsync(
            w => w.Year == year && w.Month == month,
            update,
            new FindOneAndUpdateOptions<MonthlyWashout> { ReturnDocument = ReturnDocument.After });

        // ── Defense-in-depth: auto-snapshot allocation percentages on lock ──
        // When locking, if no MonthlyAllocationOverride exists for this
        // (Year, Month) yet, create one from the washout's snapshotted
        // percentages. This ensures the allocation percentages are permanently
        // frozen per-month — even if someone later unlocks, changes the global
        // settings, and recomputes, the override row will be preferred over
        // the (now different) global defaults. Audit-logged so the admin can
        // trace the snapshot origin.
        if (locked && result is not null)
        {
            try
            {
                // Only auto-create if there ISN'T already an override (don't clobber
                // manually-entered overrides with the computed values).
                var overrides = await _settings.ListAllocationOverridesAsync();
                var hasOverride = overrides.Any(o => o.Year == year && o.Month == month);
                if (!hasOverride)
                {
                    await _settings.UpsertAllocationOverrideAsync(new MonthlyAllocationOverride
                    {
                        Year = year,
                        Month = month,
                        MarketingPercentage = result.MarketingPercentageApplied,
                        SavingsPercentage = result.SavingsPercentageApplied,
                        OwnersPercentage = result.OwnersPercentageApplied,
                        Note = $"Auto-snapshot on lock ({DateTime.UtcNow:yyyy-MM-dd HH:mm})",
                    });

                    await _audit.LogAsync(
                        action: "ALLOCATION_OVERRIDE_AUTO_SNAPSHOT",
                        entityType: "MonthlyAllocationOverride",
                        entityId: $"{year}-{month:D2}",
                        entityLabel: $"{year}-{month:D2}",
                        after: new
                        {
                            result.MarketingPercentageApplied,
                            result.SavingsPercentageApplied,
                            result.OwnersPercentageApplied,
                            Reason = "Automatic snapshot created when locking month",
                        });
                }
            }
            catch (Exception ex)
            {
                // Non-fatal: the lock itself succeeded. Log the failure so ops
                // can spot persistent snapshot issues without adding an ILogger
                // dependency (the service uses IAuditLogger exclusively).
                try
                {
                    await _audit.LogAsync(
                        action: "ALLOCATION_OVERRIDE_AUTO_SNAPSHOT_FAILED",
                        entityType: "MonthlyAllocationOverride",
                        entityId: $"{year}-{month:D2}",
                        entityLabel: $"{year}-{month:D2}",
                        after: new { Error = ex.Message });
                }
                catch { /* audit-of-failure itself failed — truly nothing to do */ }
            }
        }

        // P4-S04 — lock changes are high-impact — they freeze owner payouts
        // for an entire month. Worth a dedicated audit row.
        if (result is not null)
        {
            await _audit.LogAsync(
                action: locked ? "WASHOUT_LOCKED" : "WASHOUT_UNLOCKED",
                entityType: "MonthlyWashout",
                entityId: result.Id!,
                entityLabel: $"{year}-{month:D2}",
                after: new { result.Year, result.Month, result.Locked });
        }

        return result; // null when no washout exists yet → controller maps to 404
    }

    public async Task<OwnerDistribution> MarkOwnerDistributionPaidAsync(string distributionId)
    {
        var update = Builders<OwnerDistribution>.Update
            .Set(d => d.PaidStatus, "PAID")
            .Set(d => d.PaidAt, DateTime.UtcNow)
            .Set(d => d.UpdatedAt, DateTime.UtcNow);
        var result = await _distributions.FindOneAndUpdateAsync(
            d => d.Id == distributionId,
            update,
            new FindOneAndUpdateOptions<OwnerDistribution> { ReturnDocument = ReturnDocument.After });
        if (result is null)
            throw new InvalidOperationException("Distribution not found.");

        // P4-S04 — owner payouts are a top-tier audit target. Stamp the payment
        // amount + month so a future inquiry can answer "when was Anna paid for July?".
        await _audit.LogAsync(
            action: "DISTRIBUTION_PAID",
            entityType: "OwnerDistribution",
            entityId: distributionId,
            entityLabel: $"{result.Year}-{result.Month:D2}",
            after: new { result.OwnerStaffId, result.TotalPayable, result.Year, result.Month, result.PaidAt });

        return result;
    }

    public async Task<StaffPayable> MarkStaffPayablePaidAsync(string payableId)
    {
        var update = Builders<StaffPayable>.Update
            .Set(s => s.PaidStatus, "PAID")
            .Set(s => s.PaidAt, DateTime.UtcNow)
            .Set(s => s.UpdatedAt, DateTime.UtcNow);
        var result = await _staffPayables.FindOneAndUpdateAsync(
            s => s.Id == payableId,
            update,
            new FindOneAndUpdateOptions<StaffPayable> { ReturnDocument = ReturnDocument.After });
        if (result is null)
            throw new InvalidOperationException("Staff payable not found.");

        // P4-S04 — non-owner staff payable paid.
        await _audit.LogAsync(
            action: "PAYABLE_PAID",
            entityType: "StaffPayable",
            entityId: payableId,
            entityLabel: result.StaffName,
            after: new { result.StaffName, result.TotalPayable, result.Year, result.Month, result.PaidAt });

        return result;
    }

    public async Task<WashoutSummary> GetWashoutSummaryAsync(int month, int year)
    {
        var washout = await _washouts
            .Find(w => w.Year == year && w.Month == month)
            .FirstOrDefaultAsync();
        var distributions = await _distributions
            .Find(d => d.Year == year && d.Month == month)
            .ToListAsync();
        var staffPayables = await _staffPayables
            .Find(s => s.Year == year && s.Month == month)
            .ToListAsync();
        var partnerPayables = await _partnerPayables
            .Find(p => p.Year == year && p.Month == month)
            .SortBy(p => p.PartnerBusinessName)
            .ToListAsync();
        if (washout is not null)
        {
            await NormalisePayableBalancesAsync(washout, distributions, staffPayables, partnerPayables);
        }
        var allLoans = await _loans.ListAsync();
        var outstanding = allLoans.Where(l => l.OutstandingPrincipal > 0).ToList();

        return new WashoutSummary
        {
            Washout = washout,
            Distributions = distributions,
            StaffPayables = staffPayables,
            PartnerPayables = partnerPayables,
            OutstandingLoans = outstanding,
        };
    }

    private async Task NormalisePayableBalancesAsync(
        MonthlyWashout washout,
        List<OwnerDistribution>? distributions = null,
        List<StaffPayable>? staffPayables = null,
        List<PartnerPayable>? partnerPayables = null)
    {
        distributions ??= await _distributions
            .Find(d => d.Year == washout.Year && d.Month == washout.Month)
            .ToListAsync();
        staffPayables ??= await _staffPayables
            .Find(s => s.Year == washout.Year && s.Month == washout.Month)
            .ToListAsync();
        partnerPayables ??= await _partnerPayables
            .Find(p => p.Year == washout.Year && p.Month == washout.Month)
            .ToListAsync();

        foreach (var dist in distributions)
        {
            var expectedAllocation = SafeMultiplyPct(washout.OwnersPool, dist.EquityShareAtTime);
            var expectedTotal =
                expectedAllocation
                + dist.SalaryAmount
                + dist.ReimbursementAmount
                + dist.CommissionAmount
                + dist.BonusAmount
                + dist.LoanAdjustment
                - dist.StripeDeduction;

            if (dist.OwnersPoolAmount == washout.OwnersPool
                && dist.AllocationShare == expectedAllocation
                && dist.TotalPayable == expectedTotal)
                continue;

            dist.OwnersPoolAmount = washout.OwnersPool;
            dist.AllocationShare = expectedAllocation;
            dist.TotalPayable = expectedTotal;
            dist.UpdatedAt = DateTime.UtcNow;
            await _distributions.ReplaceOneAsync(d => d.Id == dist.Id, dist);
        }

        foreach (var row in staffPayables)
        {
            var expectedTotal =
                row.SalaryAmount
                + row.ReimbursementAmount
                + row.CommissionAmount
                + row.BonusAmount;

            if (row.TotalPayable == expectedTotal) continue;

            row.TotalPayable = expectedTotal;
            row.UpdatedAt = DateTime.UtcNow;
            await _staffPayables.ReplaceOneAsync(s => s.Id == row.Id, row);
        }

        foreach (var row in partnerPayables)
        {
            var expectedTotal = row.CommissionAmount;
            if (row.TotalPayable == expectedTotal) continue;

            row.TotalPayable = expectedTotal;
            row.UpdatedAt = DateTime.UtcNow;
            await _partnerPayables.ReplaceOneAsync(p => p.Id == row.Id, row);
        }
    }

    // ----- P2-S10: Referee commission engine ---------------------------------

    /// <summary>
    /// Fifth and final pass of <see cref="ComputeMonthlyWashoutAsync"/>:
    /// aggregates <see cref="RefereePayout"/> rows into per-partner
    /// <see cref="PartnerPayable"/> rows for this month, then writes back
    /// <see cref="MonthlyWashout.TotalReferralCommissions"/>.
    ///
    /// <para>
    /// Idempotent across recomputes: re-derived from the payout ledger every
    /// time, so a deleted invoice (which deletes its payout) drops cleanly out.
    /// PaidStatus / PaidAt are preserved across recomputes so the admin's
    /// mark-paid decisions survive a re-run, mirroring the StaffPayable contract.
    /// </para>
    /// </summary>
    private async Task ApplyPartnerPayoutsAsync(MonthlyWashout washout)
    {
        var payouts = await _refereePayouts
            .Find(r => r.Year == washout.Year && r.Month == washout.Month)
            .ToListAsync();

        // Aggregate by PartnerId (ordinal so we don't fight Mongo's case rules).
        var sumByPartner = payouts
            .GroupBy(p => p.PartnerId)
            .ToDictionary(g => g.Key, g => g.Sum(p => p.Amount));

        // Resolve display names in a single round-trip.
        var partnerIds = sumByPartner.Keys.ToList();
        var partnersById = partnerIds.Count == 0
            ? new Dictionary<string, Partner>()
            : (await _partners.Find(p => partnerIds.Contains(p.Id)).ToListAsync())
                .ToDictionary(p => p.Id!, p => p);

        var existing = await _partnerPayables
            .Find(p => p.Year == washout.Year && p.Month == washout.Month)
            .ToListAsync();
        var existingByPartner = existing.ToDictionary(p => p.PartnerId, p => p);

        var keepPartnerIds = new HashSet<string>();

        foreach (var (partnerId, amount) in sumByPartner)
        {
            existingByPartner.TryGetValue(partnerId, out var prior);
            partnersById.TryGetValue(partnerId, out var partner);
            // Defensive fallback: if the partner row was deleted but the payouts
            // remain, surface the row anyway so the admin can investigate.
            var displayName = partner?.BusinessName ?? prior?.PartnerBusinessName ?? "(missing partner)";

            var row = new PartnerPayable
            {
                Id = prior?.Id,
                PartnerId = partnerId,
                PartnerBusinessName = displayName,
                Year = washout.Year,
                Month = washout.Month,
                CommissionAmount = amount,
                TotalPayable = amount,
                PaidStatus = prior?.PaidStatus ?? "PENDING",
                PaidAt = prior?.PaidAt,
                CreatedAt = prior?.CreatedAt ?? DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };

            if (prior is null)
                await _partnerPayables.InsertOneAsync(row);
            else
                await _partnerPayables.ReplaceOneAsync(p => p.Id == prior.Id, row);

            keepPartnerIds.Add(partnerId);
        }

        // Drop stale rows (their underlying payouts were deleted).
        foreach (var stale in existing)
        {
            if (keepPartnerIds.Contains(stale.PartnerId)) continue;
            await _partnerPayables.DeleteOneAsync(p => p.Id == stale.Id);
        }

        // Write the washout-level total back so the P&L row is calc-once-read-many.
        var total = sumByPartner.Values.Sum();
        if (washout.TotalReferralCommissions != total)
        {
            washout.TotalReferralCommissions = total;
            washout.UpdatedAt = DateTime.UtcNow;
            await _washouts.ReplaceOneAsync(w => w.Id == washout.Id, washout);
        }
    }

    public async Task<IReadOnlyList<PartnerPayable>> ListPartnerPayablesAsync(int month, int year)
    {
        return await _partnerPayables
            .Find(p => p.Year == year && p.Month == month)
            .SortBy(p => p.PartnerBusinessName)
            .ToListAsync();
    }

    public async Task<PartnerPayable> MarkPartnerPayablePaidAsync(string payableId)
    {
        var update = Builders<PartnerPayable>.Update
            .Set(p => p.PaidStatus, "PAID")
            .Set(p => p.PaidAt, DateTime.UtcNow)
            .Set(p => p.UpdatedAt, DateTime.UtcNow);
        var result = await _partnerPayables.FindOneAndUpdateAsync(
            p => p.Id == payableId,
            update,
            new FindOneAndUpdateOptions<PartnerPayable> { ReturnDocument = ReturnDocument.After });
        if (result is null)
            throw new InvalidOperationException("Partner payable not found.");
        return result;
    }

    public async Task<IReadOnlyList<RefereePayout>> ListRefereePayoutsAsync(string partnerId, int month, int year)
    {
        return await _refereePayouts
            .Find(r => r.PartnerId == partnerId && r.Year == year && r.Month == month)
            .SortBy(r => r.CreatedAt)
            .ToListAsync();
    }

    // ----- P2-S11: Multi-month P&L grid --------------------------------------

    public async Task<PnlGridDto> GetPnlGridAsync(int endYear, int endMonth, int months)
    {
        // ── Input validation / normalisation ────────────────────────────────
        if (endMonth < 1 || endMonth > 12)
            throw new InvalidOperationException("End month must be between 1 and 12.");
        if (months < 1 || months > 24)
            // Keep the upper bound modest — the UI is a 12-month grid; 24 is a comfortable
            // ceiling for any future "trailing 24 months" view without inviting abuse.
            throw new InvalidOperationException("Months must be between 1 and 24.");

        // Materialise the chronologically-ordered (Year, Month) tuples that drive every column.
        // Compute by walking backwards from the (endYear, endMonth) anchor — handles year
        // wraps cleanly without manually fiddling with day-1 dates.
        var columns = new List<(int Year, int Month)>(months);
        var anchor = new DateTime(endYear, endMonth, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var i = months - 1; i >= 0; i--)
        {
            var dt = anchor.AddMonths(-i);
            columns.Add((dt.Year, dt.Month));
        }

        // ── Bulk-load source data ───────────────────────────────────────────
        // Single Mongo round-trip per collection, scoped to the date window — the
        // per-month inner loop then operates entirely in memory.
        var winStart = new DateTime(columns.First().Year, columns.First().Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var winEndExclusive = anchor.AddMonths(1); // first instant of the month AFTER the last column.

        var washoutsRange = await _washouts
            .Find(w =>
                (w.Year > winStart.Year || (w.Year == winStart.Year && w.Month >= winStart.Month)) &&
                (w.Year < endYear || (w.Year == endYear && w.Month <= endMonth)))
            .ToListAsync();
        var washoutByKey = washoutsRange.ToDictionary(w => (w.Year, w.Month));

        // COGS isn't denormalised on MonthlyWashout (it's folded into TotalFixedExpenses
        // alongside OPEX). Pull the COGS-tagged Expenses for the window and aggregate
        // per-month so we can split it out as a P&L row.
        var cogsExpenses = await _expenses
            .Find(e => e.Type == "COGS"
                    && e.DateIncurred >= winStart
                    && e.DateIncurred < winEndExclusive)
            .ToListAsync();
        var cogsByKey = cogsExpenses
            .GroupBy(e => (e.DateIncurred.Year, e.DateIncurred.Month))
            .ToDictionary(g => g.Key, g => g.Sum(e => e.Amount));

        var distributionsRange = await _distributions
            .Find(d =>
                (d.Year > winStart.Year || (d.Year == winStart.Year && d.Month >= winStart.Month)) &&
                (d.Year < endYear || (d.Year == endYear && d.Month <= endMonth)))
            .ToListAsync();

        // Owner roster snapshots — for the row labels we want the current display name
        // even when joining historical distribution rows whose owner has since renamed.
        var ownerRoster = await _owners.ListAsync();
        var ownerNameByStaffId = ownerRoster.ToDictionary(o => o.StaffId, o => o.Name);
        // Use distribution rows themselves to discover historical owners that aren't on
        // the current roster (deactivated since). They still need a row.
        foreach (var d in distributionsRange)
        {
            if (!ownerNameByStaffId.ContainsKey(d.OwnerStaffId))
                ownerNameByStaffId[d.OwnerStaffId] = "(former owner)";
        }

        // ── Discover the union of category & method keys across every column ─
        // Discover the union of category & method keys across every column.
        // Order them by total descending so the highest-grossing category is at the top
        // of its sub-section.
        var allCategoryKeys = washoutsRange
            .SelectMany(w => w.RevenueByCategory)
            .GroupBy(kv => kv.Key)
            .OrderByDescending(g => g.Sum(kv => kv.Value))
            .Select(g => g.Key)
            .ToList();
        var allMethodKeys = washoutsRange
            .SelectMany(w => w.RevenueByMethod)
            .GroupBy(kv => kv.Key)
            .OrderByDescending(g => g.Sum(kv => kv.Value))
            .Select(g => g.Key)
            .ToList();

        // ── Build the rows ───────────────────────────────────────────────────
        var rows = new List<PnlGridRow>();

        rows.Add(BuildRow("revenue.total", "Revenue", "REVENUE", false, columns,
            (y, m) => washoutByKey.TryGetValue((y, m), out var w) ? w.TotalSalesRevenue : 0m));

        // Per-category split — labels prefixed with the canonical key for stability.
        foreach (var cat in allCategoryKeys)
        {
            rows.Add(BuildRow($"revenue.category.{cat}", $"  • {Humanise(cat)}", "REVENUE_BY_CATEGORY", false, columns,
                (y, m) => washoutByKey.TryGetValue((y, m), out var w) && w.RevenueByCategory.TryGetValue(cat, out var v) ? v : 0m));
        }

        // Per-method split.
        foreach (var method in allMethodKeys)
        {
            rows.Add(BuildRow($"revenue.method.{method}", $"  via {Humanise(method)}", "REVENUE_BY_METHOD", false, columns,
                (y, m) => washoutByKey.TryGetValue((y, m), out var w) && w.RevenueByMethod.TryGetValue(method, out var v) ? v : 0m));
        }

        // Costs section. COGS first (more variable), then Payroll, then Fixed, then Capital.
        rows.Add(BuildRow("costs.cogs", "− COGS", "COSTS", false, columns,
            (y, m) => -(cogsByKey.TryGetValue((y, m), out var v) ? v : 0m)));
        rows.Add(BuildRow("costs.payroll", "− Payroll", "COSTS", false, columns,
            (y, m) => -(washoutByKey.TryGetValue((y, m), out var w) ? w.TotalPayroll : 0m)));
        rows.Add(BuildRow("costs.fixed", "− Operating Expenses", "COSTS", false, columns,
            (y, m) => -(washoutByKey.TryGetValue((y, m), out var w) ? w.TotalFixedExpenses : 0m)));
        rows.Add(BuildRow("costs.depreciation", "− Capital Depreciation", "COSTS", false, columns,
            (y, m) => -(washoutByKey.TryGetValue((y, m), out var w) ? w.TotalCapitalDepreciation : 0m)));
        rows.Add(BuildRow("costs.referral", "− Referral Commissions", "COSTS", false, columns,
            (y, m) => -(washoutByKey.TryGetValue((y, m), out var w) ? w.TotalReferralCommissions : 0m)));

        rows.Add(BuildRow("net.beforeAllocations", "Net Before Allocations", "NET", true, columns,
            (y, m) => washoutByKey.TryGetValue((y, m), out var w) ? w.TotalNetBeforeAllocations : 0m));

        rows.Add(BuildRow("alloc.marketing", "Marketing Allocation", "ALLOCATION", false, columns,
            (y, m) => washoutByKey.TryGetValue((y, m), out var w) ? w.MarketingAllocation : 0m));
        rows.Add(BuildRow("alloc.savings", "Savings Allocation", "ALLOCATION", false, columns,
            (y, m) => washoutByKey.TryGetValue((y, m), out var w) ? w.SavingsAllocation : 0m));
        rows.Add(BuildRow("alloc.ownersPool", "Owners Pool", "ALLOCATION", true, columns,
            (y, m) => washoutByKey.TryGetValue((y, m), out var w) ? w.OwnersPool : 0m));

        // Owner distribution rows — one per owner referenced anywhere in the window.
        // Indexed for fast lookup per (StaffId, Year, Month).
        var distByKey = distributionsRange
            .GroupBy(d => (d.OwnerStaffId, d.Year, d.Month))
            // Defensive against the rare case where a unique-index hiccup let two rows
            // sneak in for the same key — sum so neither is silently dropped.
            .ToDictionary(g => g.Key, g => g.Sum(d => d.TotalPayable));

        foreach (var (staffId, name) in ownerNameByStaffId.OrderBy(kv => kv.Value))
        {
            rows.Add(BuildRow($"owner.{staffId}", $"Owner: {name}", "OWNER", false, columns,
                (y, m) => distByKey.TryGetValue((staffId, y, m), out var v) ? v : 0m));
        }

        // ── Assemble & return ────────────────────────────────────────────────
        var dto = new PnlGridDto
        {
            StartYear = columns.First().Year,
            StartMonth = columns.First().Month,
            EndYear = endYear,
            EndMonth = endMonth,
            Months = months,
            Columns = columns.Select(c => new PnlGridColumn
            {
                Year = c.Year,
                Month = c.Month,
                // Server-side English month abbreviation. The page displays this as-is
                // in en-US; Vietnamese localisation can layer on top by reading Year/Month directly.
                Label = $"{System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(c.Month)} {c.Year}",
            }).ToList(),
            Rows = rows,
        };
        return dto;
    }

    /// <summary>
    /// Helper: builds one row by sampling the per-(year, month) accessor for every column,
    /// then sums the Total. Centralised to keep <see cref="GetPnlGridAsync"/> readable —
    /// every row is "label + group + projection".
    /// </summary>
    private static PnlGridRow BuildRow(
        string key,
        string label,
        string group,
        bool isSubtotal,
        IReadOnlyList<(int Year, int Month)> columns,
        Func<int, int, decimal> projection)
    {
        var values = columns.Select(c => projection(c.Year, c.Month)).ToList();
        return new PnlGridRow
        {
            Key = key,
            Label = label,
            Group = group,
            IsSubtotal = isSubtotal,
            Values = values,
            Total = values.Sum(),
        };
    }

    /// <summary>Cheap canonical-key → display-label converter, e.g. <c>"BANK_TRANSFER" → "Bank Transfer"</c>.</summary>
    private static string Humanise(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return raw;
        var lower = raw.Replace('_', ' ').ToLowerInvariant();
        return System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(lower);
    }

    // ───────────────────────────────────────────────────────────────────────
    // P2-S12: Live Investment Payback widget
    // ───────────────────────────────────────────────────────────────────────

    public async Task<PaybackSummaryDto> GetPaybackSummaryAsync()
    {
        // Two parallel reads — capital list is tiny (≤ a few dozen rows even
        // years from now); washout list is at most one-row-per-month-since-launch.
        // Sequential awaits keep the ordering deterministic for tests without a
        // measurable cost.
        var capital = await _capital.Find(_ => true).ToListAsync();
        var washouts = await _washouts.Find(_ => true).ToListAsync();

        var initial = capital.Where(c => c.IsPreOpening).Sum(c => c.PurchaseAmount);
        var postOpening = capital.Where(c => !c.IsPreOpening).Sum(c => c.PurchaseAmount);

        // Cumulative net profit: sum NetIncome up to the current calendar month
        // inclusive. Filtering server-side via (Year, Month) tuple isn't worth
        // the index pressure given the row count; do it in-memory.
        var now = DateTime.UtcNow;
        var cumulative = washouts
            .Where(w => (w.Year < now.Year)
                     || (w.Year == now.Year && w.Month <= now.Month))
            .Sum(w => w.NetIncome);

        var remaining = initial - cumulative;
        // Divide-by-zero guard: a fresh DB with no pre-opening capital records
        // shouldn't blow up the dashboard. Owners rarely care about a payback %
        // when there's nothing to pay back, so 0 is the right zero-case answer.
        var pct = initial == 0
            ? 0m
            : (cumulative / initial) * 100m;

        return new PaybackSummaryDto
        {
            InitialInvestmentVnd = initial,
            PostOpeningCapExVnd = postOpening,
            CumulativeNetProfitVnd = cumulative,
            InvestmentRemainingVnd = remaining,
            PaybackPercentage = pct,
            ComputedAt = now,
        };
    }
}
