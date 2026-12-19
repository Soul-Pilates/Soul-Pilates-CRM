using Microsoft.Extensions.Configuration;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

/// <summary>
/// Mongo-backed implementation of <see cref="ISettingsService"/>.
///
/// The Settings collection is a singleton — there is at most one document. We never
/// surface the <c>Id</c> to callers; <see cref="UpdateAsync"/> always rebinds the
/// existing Id so the document remains addressable across edits.
/// </summary>
public class SettingsService : ISettingsService
{
    private const string CollectionName = "Settings";
    private const string OverridesCollectionName = "MonthlyAllocationOverrides";

    /// <summary>Tolerance for the sum-to-100 percentage invariant. 0.01 lets rounding noise pass while catching genuine off-by-one errors.</summary>
    private const decimal AllocationTolerance = 0.01m;

    private static readonly RoleModuleDefinition[] ManagementModules =
    {
        new() { Key = "dashboard", Label = "Dashboard", Path = "/admin" },
        new() { Key = "calendar", Label = "Schedule", Path = "/admin/calendar" },
        new() { Key = "classes", Label = "Classes", Path = "/admin/classes" },
        new() { Key = "clients", Label = "Clients", Path = "/admin/clients" },
        new() { Key = "products", Label = "Products", Path = "/admin/products" },
        new() { Key = "studio-rentals", Label = "Studio Rentals", Path = "/admin/studio-rentals" },
        new() { Key = "class-blueprints", Label = "Class Blueprints", Path = "/admin/class-blueprints" },
        new() { Key = "pos", Label = "Point of Sale", Path = "/admin/pos" },
        new() { Key = "invoices", Label = "Invoices", Path = "/admin/invoices" },
        new() { Key = "bookings", Label = "Bookings", Path = "/admin/bookings" },
        new() { Key = "expenses", Label = "Expenses & P&L", Path = "/admin/expenses" },
        new() { Key = "washout", Label = "Washout", Path = "/admin/washout" },
        new() { Key = "money-tracker", Label = "Money Tracker", Path = "/admin/money-tracker" },
        new() { Key = "analytics", Label = "Analytics", Path = "/admin/analytics" },
        new() { Key = "kpi-bonus", Label = "KPI Bonus", Path = "/admin/kpi-bonus" },
        new() { Key = "staff", Label = "Team", Path = "/admin/staff" },
        new() { Key = "partners", Label = "Referrals", Path = "/admin/partners" },
        new() { Key = "promotions", Label = "Promotions tab", Path = "/admin/promotions" },
        new() { Key = "owners", Label = "Owners", Path = "/admin/owners" },
        new() { Key = "loans", Label = "Owner Loans", Path = "/admin/loans" },
        new() { Key = "audit-log", Label = "Audit Log", Path = "/admin/audit-log" },
        new() { Key = "user-access", Label = "Users & Access", Path = "/admin/access" },
        new() { Key = "settings", Label = "Settings", Path = "/admin/settings" },
    };

    private static readonly string[] ManagementRoles =
    {
        "admin",
        "superadmin",
        "owner",
        "manager",
        "receptionist",
        "accountant",
    };

    private readonly IMongoCollection<GlobalSettings> _settings;
    private readonly IMongoCollection<MonthlyAllocationOverride> _overrides;
    private readonly IMongoCollection<OwnerProfile> _ownerProfiles;

    /// <summary>
    /// Master key used for AES-256 encryption of Stripe keys at rest.
    /// Derived from JwtSettings:Secret — same credential already in the deployment pipeline.
    /// </summary>
    private readonly string _encryptionKey;

    public SettingsService(MongoDbContext db, IConfiguration configuration)
    {
        _settings = db.GetCollection<GlobalSettings>(CollectionName);
        _overrides = db.GetCollection<MonthlyAllocationOverride>(OverridesCollectionName);
        _ownerProfiles = db.GetCollection<OwnerProfile>("OwnerProfiles");
        _encryptionKey = configuration["JwtSettings:Secret"]
            ?? throw new InvalidOperationException("JwtSettings:Secret is required for settings encryption.");

        // Composite index on (Year, Month) — overrides are unique per month and we
        // query by exact pair on every washout run, so this pays for itself immediately.
        var keys = Builders<MonthlyAllocationOverride>.IndexKeys
            .Ascending(o => o.Year)
            .Ascending(o => o.Month);
        var opts = new CreateIndexOptions { Unique = true, Name = "ux_year_month" };
        _overrides.Indexes.CreateOne(new CreateIndexModel<MonthlyAllocationOverride>(keys, opts));
    }

    public async Task<GlobalSettings> GetAsync(CancellationToken ct = default)
    {
        var existing = await _settings.Find(FilterDefinition<GlobalSettings>.Empty)
            .FirstOrDefaultAsync(ct);

        if (existing == null)
        {
            // First-time bootstrap: seed defaults so callers never see an empty list.
            existing = new GlobalSettings
            {
                ExpenseCategories = GlobalSettings.DefaultExpenseCategories.ToList(),
                RoleAccessSettings = BuildDefaultRoleAccessSettings(),
            };
            await _settings.InsertOneAsync(existing, cancellationToken: ct);
            return existing;
        }

        // Backfill an existing row whose ExpenseCategories has never been set
        // (e.g. a doc seeded before P1-S04 introduced the field).
        if (existing.ExpenseCategories == null || existing.ExpenseCategories.Count == 0)
        {
            existing.ExpenseCategories = GlobalSettings.DefaultExpenseCategories.ToList();
            existing.UpdatedAt = DateTime.UtcNow;
            await _settings.ReplaceOneAsync(s => s.Id == existing.Id, existing, cancellationToken: ct);
        }

        // P1-S13 backfill: cancel windows. A row created before this slice will
        // deserialise these as 0; treat 0 as "uninitialised" and stamp the defaults
        // so /api/customer/cancel-policy never returns a misleading "0h" answer.
        var needsCancelWindowBackfill = existing.CancelWindowHoursGroup <= 0 || existing.CancelWindowHoursPrivate <= 0;
        if (needsCancelWindowBackfill)
        {
            if (existing.CancelWindowHoursGroup <= 0) existing.CancelWindowHoursGroup = 12;
            if (existing.CancelWindowHoursPrivate <= 0) existing.CancelWindowHoursPrivate = 24;
            existing.UpdatedAt = DateTime.UtcNow;
            await _settings.ReplaceOneAsync(s => s.Id == existing.Id, existing, cancellationToken: ct);
        }

        // P2-S01 backfill: a row created before this slice will deserialise
        // OwnersSplitPercentage as 0. Treat 0 (specifically) as uninitialised
        // and stamp the default 85 — the existing 5/10 marketing/savings split
        // already implied an 85% owners pool, so this is just making it explicit.
        if (existing.OwnersSplitPercentage <= 0)
        {
            existing.OwnersSplitPercentage = 85;
            existing.UpdatedAt = DateTime.UtcNow;
            await _settings.ReplaceOneAsync(s => s.Id == existing.Id, existing, cancellationToken: ct);
        }

        // Issue #5 backfill: pre-existing settings rows deserialise
        // RetentionReminderWindows as null / empty and RetentionReminderTickHours
        // as 0. Stamp the documented defaults so the background job has something
        // sane to read on first boot after the upgrade.
        var needsRetentionBackfill =
            existing.RetentionReminderWindows == null ||
            existing.RetentionReminderWindows.Count == 0 ||
            existing.RetentionReminderTickHours <= 0 ||
            existing.RetentionReminderInactivityDays <= 0;
        if (needsRetentionBackfill)
        {
            if (existing.RetentionReminderWindows == null || existing.RetentionReminderWindows.Count == 0)
                existing.RetentionReminderWindows = new List<string> { "14d", "30d" };
            if (existing.RetentionReminderTickHours <= 0)
                existing.RetentionReminderTickHours = 12;
            if (existing.RetentionReminderInactivityDays <= 0)
                existing.RetentionReminderInactivityDays = 14;
            existing.UpdatedAt = DateTime.UtcNow;
            await _settings.ReplaceOneAsync(s => s.Id == existing.Id, existing, cancellationToken: ct);
        }

        // Per-payment-method cancel windows backfill: a row created before this
        // feature will deserialise all six fields as 0. Stamp the 3h default so
        // the cancel logic and the /api/customer/cancel-policy endpoint return
        // meaningful values out of the box.
        var needsCancelTierBackfill = existing.CancelWindowHoursCreditGroup <= 0
            && existing.CancelWindowHoursCreditPrivate <= 0
            && existing.CancelWindowHoursOnlineGroup <= 0
            && existing.CancelWindowHoursOnlinePrivate <= 0
            && existing.CancelWindowHoursStudioGroup <= 0
            && existing.CancelWindowHoursStudioPrivate <= 0;
        if (needsCancelTierBackfill)
        {
            existing.CancelWindowHoursCreditGroup = 3;
            existing.CancelWindowHoursCreditPrivate = 3;
            existing.CancelWindowHoursOnlineGroup = 3;
            existing.CancelWindowHoursOnlinePrivate = 3;
            existing.CancelWindowHoursStudioGroup = 3;
            existing.CancelWindowHoursStudioPrivate = 3;
            existing.UpdatedAt = DateTime.UtcNow;
            await _settings.ReplaceOneAsync(s => s.Id == existing.Id, existing, cancellationToken: ct);
        }

        // Late reschedule backfill: eligible methods list may be null on old rows.
        if (existing.LateRescheduleEligibleMethods == null || existing.LateRescheduleEligibleMethods.Count == 0)
        {
            existing.LateRescheduleEligibleMethods = new List<string> { "PACKAGE_CREDIT", "STRIPE_DEPOSIT", "STRIPE_FULL" };
            if (existing.LateRescheduleMaxPerMonth <= 0) existing.LateRescheduleMaxPerMonth = 1;
            if (string.IsNullOrWhiteSpace(existing.LateRescheduleMode)) existing.LateRescheduleMode = "ACCOUNT";
            existing.UpdatedAt = DateTime.UtcNow;
            await _settings.ReplaceOneAsync(s => s.Id == existing.Id, existing, cancellationToken: ct);
        }

        // Materialisation horizon backfill: old rows deserialise as 0.
        // Stamp the historical default (30 days) so the background service and
        // controller don't accidentally materialise with a zero-day window.
        if (existing.MaterialisationHorizonDays <= 0)
        {
            existing.MaterialisationHorizonDays = 30;
            existing.UpdatedAt = DateTime.UtcNow;
            await _settings.ReplaceOneAsync(s => s.Id == existing.Id, existing, cancellationToken: ct);
        }

        var normalisedRoleAccess = NormaliseRoleAccessSettings(existing.RoleAccessSettings);
        if (!AreRoleAccessSettingsEquivalent(existing.RoleAccessSettings, normalisedRoleAccess))
        {
            existing.RoleAccessSettings = normalisedRoleAccess;
            existing.UpdatedAt = DateTime.UtcNow;
            await _settings.ReplaceOneAsync(s => s.Id == existing.Id, existing, cancellationToken: ct);
        }

        return existing;
    }

    public async Task<GlobalSettings> UpdateAsync(GlobalSettings update, CancellationToken ct = default)
    {
        // Always operate against the singleton row — ignore caller's Id to prevent
        // accidentally creating sibling documents that would silently fragment the settings.
        var current = await GetAsync(ct);
        update.Id = current.Id;
        update.UpdatedAt = DateTime.UtcNow;

        // P2-S01 invariant: the three percentages MUST sum to exactly 100. We refuse
        // to persist a misconfiguration because the accounting engine (P2-S03) reads
        // these directly and a bad value would silently distort owner distributions.
        ValidateAllocationTriple(update.MarketingSplitPercentage, update.SavingsSplitPercentage, update.OwnersSplitPercentage);

        // Defensive: if the caller wiped the list, fall back to defaults rather than
        // breaking every dropdown in the app.
        if (update.ExpenseCategories == null || update.ExpenseCategories.Count == 0)
        {
            update.ExpenseCategories = GlobalSettings.DefaultExpenseCategories.ToList();
        }

        // P2-S08: validate Stripe routing mode + owner-payout invariants.
        ValidateStripeRoutingMode(update);
        if (update.StripeRoutingMode == StripeRoutingModes.OwnerRouted)
        {
            await ValidateExactlyOneStripeOwnerAsync(ct);
        }

        // Issue #2 — Merge-preserve upsell fields.
        // The admin page has two save buttons: one for General/Operations settings and one
        // specifically for Payment settings (which includes the upsell section). When the
        // General save fires, it posts a JSON payload that has no upsell keys — ASP.NET
        // deserialises those as C# defaults. A naked ReplaceOneAsync would then stomp the
        // admin's carefully-configured upsell settings.
        //
        // Detection heuristic: if every upsell field in the incoming document is at its
        // C# default AND the payload has no custom headline copy, treat the section as
        // "not submitted" and carry the current DB values forward.  The Payments save
        // always sends explicit values (even when they happen to equal the defaults), so
        // the only way all of these are simultaneously at the coded defaults is when the
        // caller was a partial-payload save button that omitted the whole upsell block.
        PreserveUpsellFieldsIfAbsent(update, current);
        PreserveReceptionistKpiFieldsIfAbsent(update, current);
        PreserveRoleAccessSettingsIfAbsent(update, current);
        update.RoleAccessSettings = NormaliseRoleAccessSettings(update.RoleAccessSettings);

        // P5-S01 — Merge-preserve reservation system fields (same pattern as upsell).
        PreserveReservationFieldsIfAbsent(update, current);

        // V2 — Merge-preserve materialisation horizon (same pattern).
        PreserveMaterialisationHorizonIfAbsent(update, current);

        // V2 Schedule — Always carry forward the DB CompanySchedule (see PreserveScheduleConfigAlways).
        PreserveScheduleConfigAlways(update, current);

        // SPM-76 — Always carry forward the DB EmailTemplates. The non-email save
        // buttons never include an emailTemplates field, so a naked replace would
        // wipe every customised template. Email templates are managed exclusively
        // via the dedicated /email-templates endpoint, so it's safe to always use
        // the DB copy here.
        PreserveEmailTemplatesAlways(update, current);

        // Offers are managed exclusively via the dedicated /api/offers endpoint.
        // A general settings save deserialises Offers to the seeded code defaults
        // (not the DB state), so always carry the DB values forward here to avoid
        // clobbering the admin's toggles/edits — same lesson as the KPI reset bug.
        update.Offers = current.Offers ?? new();
        update.OffersPopupEnabled = current.OffersPopupEnabled;

        // Voucher location/promotion lists are managed via the dedicated voucher
        // config endpoint — always carry the DB values forward on a general save.
        update.VoucherLocations = current.VoucherLocations ?? new();
        update.VoucherPromotions = current.VoucherPromotions ?? new();

        // Stripe keys/enabled are edited exclusively via /settings/stripe-keys.
        // A general settings save sends empty encrypted fields + StripeEnabled=false,
        // which would silently WIPE the live keys and disable payments — always
        // carry the DB values forward. (Regression: this guard existed but was
        // never invoked, so any General/Payments save wiped the Stripe config.)
        PreserveStripeKeysIfAbsent(update, current);

        // VIP program is edited exclusively via the /settings/vip PATCH, so always
        // carry the DB values forward — an unrelated full save must never reset them.
        update.EnableVipProgram = current.EnableVipProgram;
        update.VipMinimumSpend = current.VipMinimumSpend;
        update.SuperVipMinimumSpend = current.SuperVipMinimumSpend;
        update.SuperVipMinimumClasses = current.SuperVipMinimumClasses;

        await _settings.ReplaceOneAsync(s => s.Id == current.Id, update, cancellationToken: ct);
        return update;
    }

    public async Task<GlobalSettings> UpdateOffersAsync(bool popupEnabled, List<PromoOffer> offers, CancellationToken ct = default)
    {
        var current = await GetAsync(ct);
        current.OffersPopupEnabled = popupEnabled;
        current.Offers = offers ?? new();
        await _settings.ReplaceOneAsync(s => s.Id == current.Id, current, cancellationToken: ct);
        return current;
    }

    public async Task<GlobalSettings> UpdateVoucherConfigAsync(List<VoucherLocation> locations, List<VoucherPromotion> promotions, CancellationToken ct = default)
    {
        var current = await GetAsync(ct);
        current.VoucherLocations = locations ?? new();
        current.VoucherPromotions = promotions ?? new();
        await _settings.ReplaceOneAsync(s => s.Id == current.Id, current, cancellationToken: ct);
        return current;
    }

    /// <summary>
    /// If the incoming <paramref name="update"/> has every upsell field at its C# default
    /// (strongly indicating the caller's JSON payload did not include the upsell section),
    /// copy the current DB values onto <paramref name="update"/> so the subsequent
    /// <c>ReplaceOneAsync</c> does not silently reset them.
    /// </summary>
    private static void PreserveUpsellFieldsIfAbsent(GlobalSettings update, GlobalSettings current)
    {
        var allDefaults =
            update.EnableCheckoutPackageUpsell == true &&
            update.UpsellMinSavingsPercentage == 0 &&
            update.UpsellMaxOptionsShown == 1 &&
            (update.UpsellEligibleFormats == null || update.UpsellEligibleFormats.Count == 0) &&
            update.UpsellHideForActivePackageHolders == true &&
            string.IsNullOrEmpty(update.UpsellHeadlineEn) &&
            string.IsNullOrEmpty(update.UpsellHeadlineVi) &&
            string.IsNullOrEmpty(update.UpsellPackageIdGroup) &&
            string.IsNullOrEmpty(update.UpsellPackageIdPrivate) &&
            string.IsNullOrEmpty(update.UpsellPackageIdMixed);

        if (!allDefaults) return; // Caller explicitly sent upsell fields — leave them as-is.

        update.EnableCheckoutPackageUpsell       = current.EnableCheckoutPackageUpsell;
        update.UpsellMinSavingsPercentage        = current.UpsellMinSavingsPercentage;
        update.UpsellMaxOptionsShown             = current.UpsellMaxOptionsShown;
        update.UpsellEligibleFormats             = current.UpsellEligibleFormats;
        update.UpsellHideForActivePackageHolders = current.UpsellHideForActivePackageHolders;
        update.UpsellHeadlineEn                  = current.UpsellHeadlineEn;
        update.UpsellHeadlineVi                  = current.UpsellHeadlineVi;
        update.UpsellPackageIdGroup              = current.UpsellPackageIdGroup;
        update.UpsellPackageIdPrivate            = current.UpsellPackageIdPrivate;
        update.UpsellPackageIdMixed              = current.UpsellPackageIdMixed;
    }

    /// <summary>
    /// P5-S01 — If the incoming <paramref name="update"/> has every reservation field at
    /// its C# default (indicating the caller's payload did not include the section),
    /// carry forward the current DB values so we don't accidentally reset them.
    /// </summary>
    private static void PreserveReceptionistKpiFieldsIfAbsent(GlobalSettings update, GlobalSettings current)
    {
        // Receptionist-KPI config is edited exclusively via the dedicated
        // /api/receptionist-kpi/month-settings endpoint (per-month config) and the
        // GlobalSettings copy is only a seed for the very first month. A general or
        // payments settings save NEVER carries these fields, so we ALWAYS carry the
        // DB values forward — the previous "all-defaults" heuristic was fragile
        // (the tier lists have non-empty default initialisers, so it never matched)
        // and every unrelated save silently reset EnableReceptionistKpiProgram to
        // false and the per-head commission to 0.
        update.EnableReceptionistKpiProgram = current.EnableReceptionistKpiProgram;
        update.ReceptionistKpiBonusPoolAmount = current.ReceptionistKpiBonusPoolAmount;
        update.ReceptionistDailyTaskCompletionPercent = current.ReceptionistDailyTaskCompletionPercent;
        update.ReceptionistAttendanceCommissionPerHead = current.ReceptionistAttendanceCommissionPerHead;
        update.ReceptionistAttendanceSplitMode = current.ReceptionistAttendanceSplitMode;
        update.ReceptionistDailyTasks = current.ReceptionistDailyTasks ?? new List<ReceptionistDailyTaskDefinition>();
        update.ReceptionistRevenueTiers = current.ReceptionistRevenueTiers ?? new List<ReceptionistKpiTier>();
        update.ReceptionistPackageSalesTiers = current.ReceptionistPackageSalesTiers ?? new List<ReceptionistKpiTier>();
        update.ReceptionistGoogleReviewTiers = current.ReceptionistGoogleReviewTiers ?? new List<ReceptionistKpiTier>();
    }

    private static void PreserveRoleAccessSettingsIfAbsent(GlobalSettings update, GlobalSettings current)
    {
        if (update.RoleAccessSettings != null && update.RoleAccessSettings.Count > 0) return;
        update.RoleAccessSettings = current.RoleAccessSettings ?? BuildDefaultRoleAccessSettings();
    }

    private static void PreserveReservationFieldsIfAbsent(GlobalSettings update, GlobalSettings current)
    {
        // Defaults: EnableReservationSystem=true, ExpiryMinutes=15, CleanupInterval=2
        var allDefaults =
            update.EnableReservationSystem == true &&
            update.ReservationExpiryMinutes == 15 &&
            update.ReservationCleanupIntervalMinutes == 2;

        if (!allDefaults) return; // Caller explicitly sent reservation fields.

        update.EnableReservationSystem            = current.EnableReservationSystem;
        update.ReservationExpiryMinutes           = current.ReservationExpiryMinutes;
        update.ReservationCleanupIntervalMinutes  = current.ReservationCleanupIntervalMinutes;
    }

    /// <summary>
    /// V2 — If the incoming <paramref name="update"/> has the materialisation horizon at
    /// its C# default (30), carry forward the current DB value so other save buttons
    /// that don't include the field don't silently reset an admin-tuned value.
    /// </summary>
    private static void PreserveMaterialisationHorizonIfAbsent(GlobalSettings update, GlobalSettings current)
    {
        if (update.MaterialisationHorizonDays == 30)
            update.MaterialisationHorizonDays = current.MaterialisationHorizonDays;
    }

    /// <summary>
    /// V2 Schedule — Unconditionally carries the current DB <see cref="CompanyScheduleConfig"/>
    /// onto the incoming <paramref name="update"/> document before the full-document replace.
    /// <para>
    /// The non-schedule save buttons (Financial, Operations, Payments, Integrations) never
    /// include a <c>companySchedule</c> field in their JSON payload. ASP.NET Core
    /// deserialises those missing fields as the C# property default — an empty
    /// <see cref="CompanyScheduleConfig"/> with no hours, no holidays, no overrides.
    /// Without this guard, calling <c>ReplaceOneAsync</c> would silently erase every
    /// configured operating-hour window the studio has set.
    /// </para>
    /// </summary>
    private static void PreserveScheduleConfigAlways(GlobalSettings update, GlobalSettings current)
    {
        // CompanySchedule is never submitted by non-schedule save buttons, so we
        // always use the DB copy. UpdateScheduleConfigAsync manages this sub-document
        // via a targeted $set, making it safe to carry forward unconditionally here.
        update.CompanySchedule = current.CompanySchedule ?? new CompanyScheduleConfig();
    }

    /// <summary>
    /// SPM-76 — Unconditionally carries the current DB <see cref="GlobalSettings.EmailTemplates"/>
    /// onto the incoming <paramref name="update"/> before the full-document replace.
    /// The non-email save buttons never submit an <c>emailTemplates</c> field, so
    /// ASP.NET deserialises it as an empty list; without this guard a General/Payments
    /// save would silently wipe every customised email template. Templates are only
    /// ever mutated via <c>UpdateEmailTemplateAsync</c>, so the DB copy is authoritative.
    /// </summary>
    private static void PreserveEmailTemplatesAlways(GlobalSettings update, GlobalSettings current)
    {
        update.EmailTemplates = current.EmailTemplates ?? new List<EmailTemplate>();
    }

    private static List<RoleAccessSetting> BuildDefaultRoleAccessSettings()
    {
        var allModules = ManagementModules.Select(m => m.Key).ToList();

        return new List<RoleAccessSetting>
        {
            new()
            {
                RoleKey = "admin",
                IsEnabled = true,
                EnabledModuleKeys = allModules.ToList(),
            },
            new()
            {
                RoleKey = "superadmin",
                IsEnabled = true,
                EnabledModuleKeys = new List<string> { "studio-rentals" },
            },
            new()
            {
                RoleKey = "owner",
                IsEnabled = true,
                EnabledModuleKeys = new List<string> { "studio-rentals" },
            },
            new()
            {
                RoleKey = "manager",
                IsEnabled = true,
                EnabledModuleKeys = new List<string> { "studio-rentals" },
            },
            new()
            {
                RoleKey = "receptionist",
                IsEnabled = true,
                EnabledModuleKeys = new List<string>
                {
                    "dashboard",
                    "calendar",
                    "classes",
                    "clients",
                    "products",
                    "studio-rentals",
                    "pos",
                    "invoices",
                    "bookings",
                    "kpi-bonus",
                    "partners",
                    "promotions",
                },
            },
            new()
            {
                RoleKey = "accountant",
                IsEnabled = true,
                EnabledModuleKeys = new List<string>
                {
                    "dashboard",
                    "calendar",
                    "classes",
                    "invoices",
                    "bookings",
                    "expenses",
                    "washout",
                    "money-tracker",
                    "analytics",
                    "staff",
                },
            },
        };
    }

    private static List<RoleAccessSetting> NormaliseRoleAccessSettings(List<RoleAccessSetting>? source)
    {
        var knownModules = ManagementModules
            .Select((module, index) => new { module.Key, index })
            .ToDictionary(x => x.Key, x => x.index, StringComparer.OrdinalIgnoreCase);
        var defaults = BuildDefaultRoleAccessSettings()
            .ToDictionary(x => x.RoleKey, x => x, StringComparer.OrdinalIgnoreCase);
        var sourceByRole = (source ?? new List<RoleAccessSetting>())
            .Where(x => !string.IsNullOrWhiteSpace(x.RoleKey))
            .GroupBy(x => x.RoleKey.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

        var output = new List<RoleAccessSetting>();
        foreach (var roleKey in ManagementRoles)
        {
            var baseline = defaults[roleKey];
            sourceByRole.TryGetValue(roleKey, out var existing);

            var enabledModules = (existing?.EnabledModuleKeys ?? baseline.EnabledModuleKeys)
                .Where(moduleKey => !string.IsNullOrWhiteSpace(moduleKey))
                .Select(moduleKey => moduleKey.Trim().ToLowerInvariant())
                .Where(moduleKey => knownModules.ContainsKey(moduleKey))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(moduleKey => knownModules[moduleKey])
                .ToList();

            var isEnabled = existing?.IsEnabled ?? baseline.IsEnabled;
            if (roleKey == "receptionist"
                && enabledModules.Contains("promotions", StringComparer.OrdinalIgnoreCase)
                && !enabledModules.Contains("partners", StringComparer.OrdinalIgnoreCase))
            {
                enabledModules = enabledModules
                    .Append("partners")
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(moduleKey => knownModules[moduleKey])
                    .ToList();
            }
            if (roleKey != "admin")
            {
                enabledModules = enabledModules
                    .Where(moduleKey => !string.Equals(moduleKey, "settings", StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
            if (roleKey == "admin")
            {
                isEnabled = true;
                if (!enabledModules.Contains("settings", StringComparer.OrdinalIgnoreCase))
                    enabledModules.Add("settings");
                // Stored admin configs predate this module; admin must always see it.
                if (!enabledModules.Contains("money-tracker", StringComparer.OrdinalIgnoreCase))
                    enabledModules.Add("money-tracker");
                enabledModules = enabledModules
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(moduleKey => knownModules[moduleKey])
                    .ToList();
            }

            output.Add(new RoleAccessSetting
            {
                RoleKey = roleKey,
                IsEnabled = isEnabled,
                EnabledModuleKeys = enabledModules,
            });
        }

        return output;
    }

    private static bool AreRoleAccessSettingsEquivalent(
        List<RoleAccessSetting>? current,
        List<RoleAccessSetting>? normalised)
    {
        if (current == null || normalised == null) return false;

        // Compare the stored settings as-is against the normalised copy; normalising
        // both sides made every pair look identical, so new modules never reached
        // already-stored role configs.
        var left = current;
        var right = normalised;
        if (current.Count != right.Count) return false;
        if (left.Count != right.Count) return false;

        for (var i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i].RoleKey, right[i].RoleKey, StringComparison.OrdinalIgnoreCase))
                return false;
            if (left[i].IsEnabled != right[i].IsEnabled)
                return false;
            if (left[i].EnabledModuleKeys.Count != right[i].EnabledModuleKeys.Count)
                return false;

            for (var j = 0; j < left[i].EnabledModuleKeys.Count; j++)
            {
                if (!string.Equals(left[i].EnabledModuleKeys[j], right[i].EnabledModuleKeys[j], StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }

        return true;
    }

    public async Task<GlobalSettings> UpdateRetentionAsync(RetentionSettingsPatch patch, CancellationToken ct = default)
    {
        // Read-modify-write the singleton so we don't accidentally overwrite
        // unrelated fields with their zero-values. We use an explicit $set
        // builder so future migrations can swap to a true MongoDB partial
        // update without changing the call site.
        var current = await GetAsync(ct);

        // Defensive clamps — the admin UI already validates, but the API
        // is public surface area.
        if (patch.RetentionReminderInactivityDays < 1) patch.RetentionReminderInactivityDays = 1;
        if (patch.RetentionReminderTickHours < 1) patch.RetentionReminderTickHours = 1;
        if (patch.RetentionReminderMinCreditsRemaining < 0) patch.RetentionReminderMinCreditsRemaining = 0;
        patch.RetentionReminderWindows ??= new();

        var update = Builders<GlobalSettings>.Update
            .Set(s => s.EnableRetentionReminders, patch.EnableRetentionReminders)
            .Set(s => s.RetentionReminderInactivityDays, patch.RetentionReminderInactivityDays)
            .Set(s => s.RetentionReminderTickHours, patch.RetentionReminderTickHours)
            .Set(s => s.RetentionReminderMinCreditsRemaining, patch.RetentionReminderMinCreditsRemaining)
            .Set(s => s.RetentionReminderWindows, patch.RetentionReminderWindows)
            .Set(s => s.UpdatedAt, DateTime.UtcNow);

        await _settings.UpdateOneAsync(s => s.Id == current.Id, update, cancellationToken: ct);
        return await GetAsync(ct);
    }

    public async Task<GlobalSettings> UpdateVipAsync(VipSettingsPatch patch, CancellationToken ct = default)
    {
        var current = await GetAsync(ct);

        // Defensive clamps — the API is public surface area.
        if (patch.VipMinimumSpend < 0) patch.VipMinimumSpend = 0;
        if (patch.SuperVipMinimumSpend < 0) patch.SuperVipMinimumSpend = 0;
        if (patch.SuperVipMinimumClasses < 0) patch.SuperVipMinimumClasses = 0;

        var update = Builders<GlobalSettings>.Update
            .Set(s => s.EnableVipProgram, patch.EnableVipProgram)
            .Set(s => s.VipMinimumSpend, patch.VipMinimumSpend)
            .Set(s => s.SuperVipMinimumSpend, patch.SuperVipMinimumSpend)
            .Set(s => s.SuperVipMinimumClasses, patch.SuperVipMinimumClasses)
            .Set(s => s.UpdatedAt, DateTime.UtcNow);

        await _settings.UpdateOneAsync(s => s.Id == current.Id, update, cancellationToken: ct);
        return await GetAsync(ct);
    }

    /// <summary>Reject anything other than the two recognised modes — protects the engine from typos in admin UI.</summary>
    private static void ValidateStripeRoutingMode(GlobalSettings update)
    {
        if (update.StripeRoutingMode != StripeRoutingModes.CompanyAccount &&
            update.StripeRoutingMode != StripeRoutingModes.OwnerRouted)
        {
            throw new InvalidOperationException(
                $"StripeRoutingMode must be '{StripeRoutingModes.CompanyAccount}' or '{StripeRoutingModes.OwnerRouted}'.");
        }
    }

    /// <summary>
    /// When <c>OWNER_ROUTED</c>: exactly one currently-active owner must carry the
    /// <c>ReceivesStripePayouts=true</c> flag. Zero or 2+ are both ambiguous.
    /// </summary>
    private async Task ValidateExactlyOneStripeOwnerAsync(CancellationToken ct)
    {
        var profiles = await _ownerProfiles
            .Find(o => o.ReceivesStripePayouts == true && o.IsActiveOwner == true)
            .ToListAsync(ct);
        if (profiles.Count != 1)
        {
            throw new InvalidOperationException(
                $"OWNER_ROUTED requires exactly one active owner with ReceivesStripePayouts=true (found {profiles.Count}).");
        }
    }

    public async Task<(decimal MarketingPct, decimal SavingsPct, decimal OwnersPct)> GetEffectiveAllocationAsync(int year, int month, CancellationToken ct = default)
    {
        var ovr = await _overrides
            .Find(o => o.Year == year && o.Month == month)
            .FirstOrDefaultAsync(ct);

        if (ovr is not null)
        {
            return (ovr.MarketingPercentage, ovr.SavingsPercentage, ovr.OwnersPercentage);
        }

        var settings = await GetAsync(ct);
        return (settings.MarketingSplitPercentage, settings.SavingsSplitPercentage, settings.OwnersSplitPercentage);
    }

    public async Task<List<MonthlyAllocationOverride>> ListAllocationOverridesAsync(CancellationToken ct = default)
    {
        return await _overrides
            .Find(FilterDefinition<MonthlyAllocationOverride>.Empty)
            .SortByDescending(o => o.Year)
            .ThenByDescending(o => o.Month)
            .ToListAsync(ct);
    }

    public async Task<MonthlyAllocationOverride> UpsertAllocationOverrideAsync(MonthlyAllocationOverride payload, CancellationToken ct = default)
    {
        if (payload.Month < 1 || payload.Month > 12)
        {
            throw new InvalidOperationException($"Month must be 1–12; got {payload.Month}.");
        }
        if (payload.Year < 2000 || payload.Year > 2100)
        {
            throw new InvalidOperationException($"Year out of plausible range; got {payload.Year}.");
        }

        ValidateAllocationTriple(payload.MarketingPercentage, payload.SavingsPercentage, payload.OwnersPercentage);

        // Upsert keyed on (Year, Month). The unique index in the ctor protects us
        // from concurrent inserts racing — they fail the duplicate-key, the second
        // attempt re-runs and the ReplaceOne wins.
        var existing = await _overrides
            .Find(o => o.Year == payload.Year && o.Month == payload.Month)
            .FirstOrDefaultAsync(ct);

        if (existing is null)
        {
            payload.Id = string.Empty; // Mongo will generate
            payload.CreatedAt = DateTime.UtcNow;
            payload.UpdatedAt = DateTime.UtcNow;
            await _overrides.InsertOneAsync(payload, cancellationToken: ct);
            return payload;
        }

        payload.Id = existing.Id;
        payload.CreatedAt = existing.CreatedAt;
        payload.UpdatedAt = DateTime.UtcNow;
        await _overrides.ReplaceOneAsync(o => o.Id == existing.Id, payload, cancellationToken: ct);
        return payload;
    }

    public async Task DeleteAllocationOverrideAsync(string id, CancellationToken ct = default)
    {
        await _overrides.DeleteOneAsync(o => o.Id == id, ct);
    }

    /// <summary>
    /// Throws if the triple doesn't sum to 100 (within <see cref="AllocationTolerance"/>)
    /// or any value is negative. Used by both the global-settings update path and
    /// the per-month override upsert path so the invariant is enforced uniformly.
    /// </summary>
    private static void ValidateAllocationTriple(decimal marketing, decimal savings, decimal owners)
    {
        if (marketing < 0 || savings < 0 || owners < 0)
        {
            throw new InvalidOperationException(
                $"Allocation percentages must be non-negative. Got Marketing={marketing}, Savings={savings}, Owners={owners}.");
        }

        var sum = marketing + savings + owners;
        if (Math.Abs(sum - 100m) > AllocationTolerance)
        {
            throw new InvalidOperationException(
                $"Allocation percentages must sum to 100. Marketing ({marketing}) + Savings ({savings}) + Owners ({owners}) = {sum}.");
        }
    }

    // ── V2 Schedule: Company Operating Hours ─────────────────────────────

    public async Task<CompanyScheduleConfig> GetScheduleConfigAsync(CancellationToken ct = default)
    {
        var settings = await GetAsync(ct);
        return settings.CompanySchedule ?? new CompanyScheduleConfig();
    }

    public async Task<CompanyScheduleConfig> UpdateScheduleConfigAsync(CompanyScheduleConfig config, CancellationToken ct = default)
    {
        ValidateScheduleConfig(config);

        var current = await GetAsync(ct);

        var update = Builders<GlobalSettings>.Update
            .Set(s => s.CompanySchedule, config)
            .Set(s => s.UpdatedAt, DateTime.UtcNow);

        await _settings.UpdateOneAsync(s => s.Id == current.Id, update, cancellationToken: ct);
        return config;
    }

    // ── V2: Materialisation Horizon — Targeted Update ─────────────────────

    public async Task<int> UpdateMaterialisationHorizonAsync(int horizonDays, CancellationToken ct = default)
    {
        if (horizonDays < 7) horizonDays = 7;
        if (horizonDays > 365) horizonDays = 365;

        var current = await GetAsync(ct);

        var update = Builders<GlobalSettings>.Update
            .Set(s => s.MaterialisationHorizonDays, horizonDays)
            .Set(s => s.UpdatedAt, DateTime.UtcNow);

        await _settings.UpdateOneAsync(s => s.Id == current.Id, update, cancellationToken: ct);
        return horizonDays;
    }

    /// <summary>
    /// Validates a <see cref="CompanyScheduleConfig"/> before persistence.
    /// V2: Covers multi-window hours and date override windows.
    /// </summary>
    private static void ValidateScheduleConfig(CompanyScheduleConfig config)
    {
        // ── Company Weekly Hours ──
        if (config.WeeklyHours != null)
        {
            foreach (var (dayKey, hours) in config.WeeklyHours)
            {
                if (dayKey < 0 || dayKey > 6)
                    throw new InvalidOperationException($"Invalid day-of-week key: {dayKey}. Must be 0 (Sunday) through 6 (Saturday).");

                ValidateDayHours(hours, $"company day {dayKey}");
            }
        }

        // ── Holidays ──
        if (config.Holidays != null)
        {
            var seenDates = new HashSet<string>();
            foreach (var h in config.Holidays)
            {
                if (!DateTime.TryParseExact(h.Date, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out _))
                    throw new InvalidOperationException($"Invalid holiday date '{h.Date}'. Expected yyyy-MM-dd format.");

                if (!seenDates.Add(h.Date))
                    throw new InvalidOperationException($"Duplicate holiday date '{h.Date}'.");
            }
        }

        // ── Date Overrides ──
        if (config.DateOverrides != null)
        {
            var seenDates = new HashSet<string>();
            foreach (var o in config.DateOverrides)
            {
                if (!DateTime.TryParseExact(o.Date, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out _))
                    throw new InvalidOperationException($"Invalid override date '{o.Date}'. Expected yyyy-MM-dd format.");

                if (!seenDates.Add(o.Date))
                    throw new InvalidOperationException($"Duplicate override date '{o.Date}'.");

                // Validate override windows if present, else validate single Open/Close
                if (o.Windows is { Count: > 0 })
                {
                    ValidateWindows(o.Windows, $"date override {o.Date}");
                }
                else
                {
                    if (!TryParseTime(o.Open, out var openTime))
                        throw new InvalidOperationException($"Invalid override opening time '{o.Open}' for date {o.Date}.");

                    if (!TryParseTime(o.Close, out var closeTime))
                        throw new InvalidOperationException($"Invalid override closing time '{o.Close}' for date {o.Date}.");

                    if (closeTime <= openTime)
                        throw new InvalidOperationException($"Override closing time '{o.Close}' must be after opening time '{o.Open}' for date {o.Date}.");
                }
            }
        }
    }

    /// <summary>
    /// Validates a <see cref="DayHours"/>: if Windows are populated, validates each window
    /// and checks for overlaps. Otherwise validates the single Open/Close pair.
    /// </summary>
    private static void ValidateDayHours(DayHours hours, string context)
    {
        // Multi-window mode takes precedence
        if (hours.Windows is { Count: > 0 })
        {
            ValidateWindows(hours.Windows, context);
            return;
        }

        // Single-window fallback
        if (!TryParseTime(hours.Open, out var openTime))
            throw new InvalidOperationException($"Invalid opening time '{hours.Open}' for {context}. Expected HH:mm format.");

        if (!TryParseTime(hours.Close, out var closeTime))
            throw new InvalidOperationException($"Invalid closing time '{hours.Close}' for {context}. Expected HH:mm format.");

        if (closeTime <= openTime)
            throw new InvalidOperationException($"Closing time '{hours.Close}' must be after opening time '{hours.Open}' for {context}.");
    }

    /// <summary>
    /// Validates a list of <see cref="TimeWindow"/>: each must have valid Open &lt; Close,
    /// and windows must not overlap.
    /// </summary>
    private static void ValidateWindows(List<TimeWindow> windows, string context)
    {
        var parsed = new List<(TimeSpan Open, TimeSpan Close)>();

        foreach (var w in windows)
        {
            if (!TryParseTime(w.Open, out var wOpen))
                throw new InvalidOperationException($"Invalid window opening time '{w.Open}' for {context}. Expected HH:mm format.");

            if (!TryParseTime(w.Close, out var wClose))
                throw new InvalidOperationException($"Invalid window closing time '{w.Close}' for {context}. Expected HH:mm format.");

            if (wClose <= wOpen)
                throw new InvalidOperationException($"Window closing time '{w.Close}' must be after opening time '{w.Open}' for {context}.");

            parsed.Add((wOpen, wClose));
        }

        // Check for overlapping windows (sort by open time, then check adjacent)
        parsed.Sort((a, b) => a.Open.CompareTo(b.Open));
        for (int i = 1; i < parsed.Count; i++)
        {
            if (parsed[i].Open < parsed[i - 1].Close)
                throw new InvalidOperationException($"Overlapping windows detected for {context}: window ending at '{parsed[i - 1].Close:hh\\:mm}' overlaps with window starting at '{parsed[i].Open:hh\\:mm}'.");
        }
    }


    private static bool TryParseTime(string? time, out TimeSpan result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(time)) return false;
        return TimeSpan.TryParseExact(time, @"hh\:mm", null, out result);
    }

    // ── Stripe Key Preservation ─────────────────────────────────────────────

    /// <summary>
    /// Stripe keys are managed via a dedicated endpoint (<c>POST /api/settings/stripe-keys</c>).
    /// The main settings save (both Financial and Payments tabs) does not include them,
    /// so we always carry forward the existing encrypted values to prevent accidental wipe.
    /// </summary>
    private static void PreserveStripeKeysIfAbsent(GlobalSettings update, GlobalSettings current)
    {
        // The main save endpoint never sends Stripe key data — the incoming
        // update will always have empty strings for these encrypted fields.
        // Always copy them from the current DB state.
        if (string.IsNullOrEmpty(update.StripePublishableKeyEncrypted))
            update.StripePublishableKeyEncrypted = current.StripePublishableKeyEncrypted;
        if (string.IsNullOrEmpty(update.StripeSecretKeyEncrypted))
            update.StripeSecretKeyEncrypted = current.StripeSecretKeyEncrypted;
        if (string.IsNullOrEmpty(update.StripeWebhookSecretEncrypted))
            update.StripeWebhookSecretEncrypted = current.StripeWebhookSecretEncrypted;

        // Always preserve StripeEnabled from the DB state — this field is only
        // modified via the dedicated stripe-keys endpoint. The main settings
        // save always sends the C# default (false) which would silently
        // disable payments on every General-tab save without this guard.
        update.StripeEnabled = current.StripeEnabled;
    }

    // ── Stripe Key Management ───────────────────────────────────────────────

    public async Task<StripeConfigResult> GetDecryptedStripeConfigAsync(CancellationToken ct = default)
    {
        var settings = await GetAsync(ct);

        return new StripeConfigResult
        {
            Enabled = settings.StripeEnabled,
            PublishableKey = SafeDecrypt(settings.StripePublishableKeyEncrypted),
            SecretKey = SafeDecrypt(settings.StripeSecretKeyEncrypted),
            WebhookSecret = SafeDecrypt(settings.StripeWebhookSecretEncrypted),
        };
    }

    public async Task UpdateStripeKeysAsync(
        bool enabled,
        string? publishableKey,
        string? secretKey,
        string? webhookSecret,
        CancellationToken ct = default)
    {
        var current = await GetAsync(ct);

        var updateDef = Builders<GlobalSettings>.Update
            .Set(s => s.StripeEnabled, enabled)
            .Set(s => s.UpdatedAt, DateTime.UtcNow);

        // Only update a key field if a non-null value was supplied.
        // Null means "leave the current value unchanged".
        if (publishableKey is not null)
            updateDef = updateDef.Set(s => s.StripePublishableKeyEncrypted,
                SettingsEncryptionHelper.Encrypt(publishableKey, _encryptionKey));

        if (secretKey is not null)
            updateDef = updateDef.Set(s => s.StripeSecretKeyEncrypted,
                SettingsEncryptionHelper.Encrypt(secretKey, _encryptionKey));

        if (webhookSecret is not null)
            updateDef = updateDef.Set(s => s.StripeWebhookSecretEncrypted,
                SettingsEncryptionHelper.Encrypt(webhookSecret, _encryptionKey));

        await _settings.UpdateOneAsync(s => s.Id == current.Id, updateDef, cancellationToken: ct);
    }

    // ── SPM-76: Editable Email Templates ────────────────────────────────────

    public async Task<List<EmailTemplate>> GetEmailTemplatesAsync(CancellationToken ct = default)
    {
        var settings = await GetAsync(ct);
        var stored = settings.EmailTemplates ?? new List<EmailTemplate>();
        var defaults = EmailTemplateDefaults.All();

        // Build the result in catalogue order. For each known built-in template,
        // use the stored override if one exists (preserving its possibly-blank
        // Subject/BodyHtml so the UI can show "using default"), otherwise emit the
        // default. Always stamp the built-in Name + variable metadata so a stored
        // row that predates a metadata change still surfaces the current vars.
        // The RETURNED list shows RESOLVED content (a blank stored field -> the built-in
        // default) so the admin editor is never blank, plus the built-in defaults (for the
        // "Reset to default" button) and an IsCustomised flag (for the badge). The PERSISTED
        // skeleton keeps the raw blank/stored values so the "blank => use default at
        // send-time" contract — and future-default tracking — is preserved.
        var result = new List<EmailTemplate>(defaults.Count);
        var skeleton = new List<EmailTemplate>(defaults.Count);
        var seededAny = false;

        foreach (var def in defaults)
        {
            var existing = stored.FirstOrDefault(t => t.Id == def.Id);
            if (existing == null) seededAny = true;

            var rawSubject = existing?.Subject ?? "";
            var rawBody = existing?.BodyHtml ?? "";
            var isCustomised = !string.IsNullOrWhiteSpace(rawSubject) || !string.IsNullOrWhiteSpace(rawBody);

            // Raw skeleton row (persisted) — keeps blank = use default.
            skeleton.Add(new EmailTemplate
            {
                Id = def.Id,
                Name = def.Name,
                Subject = rawSubject,
                BodyHtml = rawBody,
                RequiredVariables = new List<string>(def.RequiredVariables),
                AvailableVariables = new List<string>(def.AvailableVariables),
            });

            // Resolved row (returned to the editor).
            result.Add(new EmailTemplate
            {
                Id = def.Id,
                Name = def.Name,
                Subject = string.IsNullOrWhiteSpace(rawSubject) ? def.Subject : rawSubject,
                BodyHtml = string.IsNullOrWhiteSpace(rawBody) ? def.BodyHtml : rawBody,
                DefaultSubject = def.Subject,
                DefaultBodyHtml = def.BodyHtml,
                IsCustomised = isCustomised,
                RequiredVariables = new List<string>(def.RequiredVariables),
                AvailableVariables = new List<string>(def.AvailableVariables),
            });
        }

        // Persist the raw skeleton once so subsequent reads are stable. Only write when we
        // added a missing template or there were unknown/extra rows to prune.
        var hadUnknown = stored.Any(t => defaults.All(d => d.Id != t.Id));
        if (seededAny || hadUnknown || stored.Count == 0)
        {
            settings.EmailTemplates = skeleton;
            settings.UpdatedAt = DateTime.UtcNow;
            await _settings.ReplaceOneAsync(s => s.Id == settings.Id, settings, cancellationToken: ct);
        }

        return result;
    }

    public async Task<EmailTemplate?> GetResolvedEmailTemplateAsync(string id, CancellationToken ct = default)
    {
        var def = EmailTemplateDefaults.ById(id);
        if (def == null) return null; // unknown id — caller must use its hardcoded fallback

        var settings = await GetAsync(ct);
        var stored = (settings.EmailTemplates ?? new List<EmailTemplate>())
            .FirstOrDefault(t => t.Id == id);

        // Resolve each field independently: a blank stored field falls back to the
        // built-in default so a partially-customised template never sends a blank
        // subject or body.
        var subject = stored != null && !string.IsNullOrWhiteSpace(stored.Subject)
            ? stored.Subject
            : def.Subject;
        var body = stored != null && !string.IsNullOrWhiteSpace(stored.BodyHtml)
            ? stored.BodyHtml
            : def.BodyHtml;

        return new EmailTemplate
        {
            Id = def.Id,
            Name = def.Name,
            Subject = subject,
            BodyHtml = body,
            RequiredVariables = new List<string>(def.RequiredVariables),
            AvailableVariables = new List<string>(def.AvailableVariables),
            // Carry the stored auto-send flag through. Without this the resolved
            // copy defaulted to true, so the enabled-toggle PATCH echoed back
            // IsEnabled=true and the admin UI snapped the switch straight back on.
            IsEnabled = stored?.IsEnabled ?? true,
            IsCustomised = stored != null
                && (!string.IsNullOrWhiteSpace(stored.Subject)
                    || !string.IsNullOrWhiteSpace(stored.BodyHtml)),
        };
    }

    public async Task<EmailTemplate> UpdateEmailTemplateAsync(string id, string subject, string bodyHtml, CancellationToken ct = default)
    {
        var def = EmailTemplateDefaults.ById(id);
        if (def == null)
            throw new InvalidOperationException($"Unknown email template id '{id}'.");

        subject ??= "";
        bodyHtml ??= "";

        // Required-variable validation. A blank field means "use the built-in
        // default" for that field, so it can't be missing a variable — only
        // validate the non-blank fields. We check the COMBINED non-blank text so a
        // variable that legitimately lives only in the subject (or only the body)
        // still counts as present.
        var subjectProvided = !string.IsNullOrWhiteSpace(subject);
        var bodyProvided = !string.IsNullOrWhiteSpace(bodyHtml);

        // Validate the EFFECTIVE content that will actually be sent: a blank field
        // resolves to the built-in default (which always contains its variables). So
        // customising ONLY the subject (leaving the body on default) still passes when a
        // required variable lives in the body, and vice-versa.
        if (subjectProvided || bodyProvided)
        {
            var effSubject = subjectProvided ? subject : def.Subject;
            var effBody = bodyProvided ? bodyHtml : def.BodyHtml;
            var combined = effSubject + "\n" + effBody;
            foreach (var v in def.RequiredVariables)
            {
                if (!combined.Contains("{" + v + "}", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Email template '{def.Name}' is missing the required variable {{{v}}}. " +
                        $"It must appear in the subject or body.");
                }
            }
        }

        var settings = await GetAsync(ct);
        var list = settings.EmailTemplates ?? new List<EmailTemplate>();

        // Re-seed the skeleton if this template row is absent (e.g. an old doc that
        // predates SPM-76). GetEmailTemplatesAsync would do this, but we keep the
        // write self-contained here so the update path doesn't depend on a prior read.
        var entry = list.FirstOrDefault(t => t.Id == id);
        if (entry == null)
        {
            entry = new EmailTemplate { Id = id };
            list.Add(entry);
        }

        entry.Name = def.Name;
        entry.Subject = subject;
        entry.BodyHtml = bodyHtml;
        entry.RequiredVariables = new List<string>(def.RequiredVariables);
        entry.AvailableVariables = new List<string>(def.AvailableVariables);

        // Prune any unknown rows so the stored list stays aligned with the catalogue.
        list = list.Where(t => EmailTemplateDefaults.ById(t.Id) != null).ToList();

        settings.EmailTemplates = list;
        settings.UpdatedAt = DateTime.UtcNow;
        await _settings.ReplaceOneAsync(s => s.Id == settings.Id, settings, cancellationToken: ct);

        // Return the RESOLVED template (blanks filled with defaults) so the caller
        // sees exactly what will be sent.
        return (await GetResolvedEmailTemplateAsync(id, ct))!;
    }

    public async Task<EmailTemplate> SetEmailTemplateEnabledAsync(string id, bool isEnabled, CancellationToken ct = default)
    {
        var def = EmailTemplateDefaults.ById(id);
        if (def == null)
            throw new InvalidOperationException($"Unknown email template id '{id}'.");

        var settings = await GetAsync(ct);
        var list = settings.EmailTemplates ?? new List<EmailTemplate>();
        var entry = list.FirstOrDefault(t => t.Id == id);
        if (entry == null)
        {
            entry = new EmailTemplate { Id = id, Name = def.Name };
            list.Add(entry);
        }
        entry.IsEnabled = isEnabled;
        settings.EmailTemplates = list.Where(t => EmailTemplateDefaults.ById(t.Id) != null).ToList();
        settings.UpdatedAt = DateTime.UtcNow;
        await _settings.ReplaceOneAsync(s => s.Id == settings.Id, settings, cancellationToken: ct);
        return (await GetResolvedEmailTemplateAsync(id, ct))!;
    }

    /// <summary>
    /// Decrypt a stored value, returning empty string on any failure
    /// (empty input, corrupted data, key rotation). This prevents a
    /// single corrupted field from crashing the entire settings load.
    /// </summary>
    private string SafeDecrypt(string? encrypted)
    {
        if (string.IsNullOrEmpty(encrypted)) return "";
        try
        {
            return SettingsEncryptionHelper.Decrypt(encrypted, _encryptionKey);
        }
        catch
        {
            return "";
        }
    }
}
