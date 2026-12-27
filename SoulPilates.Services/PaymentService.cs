using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Core.Notifications;
using SoulPilates.Infrastructure.Data;
using Stripe;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace SoulPilates.Services;

/// <summary>Booking checkout, payOS settlement and verified legacy Stripe notifications.</summary>
public partial class PaymentService : IPaymentService, IPayOsService
{
    private readonly MongoDbContext _db;
    private readonly ISePaySource? _sePay;
    private readonly IPayOsGateway? _gateway;
    /// <summary>Hardcoded currency — never configurable.</summary>
    private const string Currency = "VND";

    private readonly IMongoCollection<PaymentRecord> _payments;
    private readonly IMongoCollection<Attendance> _attendances;
    private readonly IMongoCollection<CalendarSession> _sessions;
    private readonly IMongoCollection<ClassBlueprint> _blueprints;
    private readonly IMongoCollection<StripeProcessedEvent> _processedEvents;
    // P5-PWA — Look up the instructor's UserId when firing the "New booking" push.
    private readonly IMongoCollection<Staff> _staff;
    // Issue #2 / #4 — needed to compute upsell suggestions and read Invoice rows
    // for the package-purchase intent flow.
    private readonly IMongoCollection<SoulPilates.Modules.Catalog.Contracts.Product> _products;
    private readonly IMongoCollection<ClientPackage> _clientPackages;
    private readonly IMongoCollection<CustomerAccount> _accounts;
    private readonly IMongoCollection<SoulPilates.Core.Entities.Invoice> _invoices;
    // SPM — win-back throttle reset on a genuine (Stripe-confirmed) online booking.
    private readonly IMongoCollection<Client> _clients;
    private readonly ISettingsService _settingsService;
    private readonly ILogger<PaymentService> _logger;
    private readonly IAuditLogger _audit;
    private readonly INotificationPublisher _notifications;
    private readonly IInvoiceService _invoiceService;
    private readonly IWalletService _walletService;
    private readonly IEmailService _emailService;

    public PaymentService(
        MongoDbContext db,
        ISettingsService settingsService,
        ILogger<PaymentService> logger,
        IAuditLogger audit,
        INotificationPublisher notifications,
        IInvoiceService invoiceService,
        IWalletService walletService,
        IEmailService emailService, IPayOsGateway? gateway = null, ISePaySource? sePay = null)
    {
        _db = db;
        _gateway = gateway;
        _sePay = sePay;
        _payments = db.GetCollection<PaymentRecord>("PaymentRecords");
        _attendances = db.GetCollection<Attendance>("Attendances");
        _sessions = db.GetCollection<CalendarSession>("CalendarSessions");
        _blueprints = db.GetCollection<ClassBlueprint>("ClassBlueprints");
        _processedEvents = db.GetCollection<StripeProcessedEvent>("StripeProcessedEvents");
        _staff = db.GetCollection<Staff>("Staff");
        _products = db.GetCollection<SoulPilates.Modules.Catalog.Contracts.Product>("Products");
        _clientPackages = db.GetCollection<ClientPackage>("ClientPackages");
        _invoices = db.GetCollection<SoulPilates.Core.Entities.Invoice>("Invoices");
        _accounts = db.GetCollection<CustomerAccount>("CustomerAccounts");
        _clients = db.GetCollection<Client>("Clients");
        _settingsService = settingsService;
        _logger = logger;
        _audit = audit;
        _notifications = notifications;
        _invoiceService = invoiceService;
        _walletService = walletService;
        _emailService = emailService;

        // Best-effort unique-index creation for idempotent dedup. Mongo treats CreateOne as idempotent itself.
        try
        {
            var idxKeys = Builders<StripeProcessedEvent>.IndexKeys.Ascending(e => e.EventId);
            var idxOpts = new CreateIndexOptions { Unique = true, Name = "ux_stripe_event_id" };
            _processedEvents.Indexes.CreateOne(new CreateIndexModel<StripeProcessedEvent>(idxKeys, idxOpts));
        }
        catch (Exception ex)
        {
            // Non-fatal: a transient connection problem at startup shouldn't crash the service container.
            // Dedup still works at the application layer; this just removes a defence-in-depth safety net for the duration.
            _logger.LogWarning(ex, "Could not ensure unique index on StripeProcessedEvents.EventId. Dedup races will be handled in code.");
        }
    }

    /// <summary>
    /// SPM — win-back throttle reset. A confirmed online booking is a genuine new
    /// booking, so clear <see cref="Client.WinBackEmailSentAt"/> to re-arm a future
    /// win-back if the client lapses again. Best-effort — never breaks the payment
    /// or webhook path.
    /// </summary>
    private async Task ClearWinBackThrottleAsync(string? clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId)) return;
        try
        {
            await _clients.UpdateOneAsync(
                c => c.Id == clientId,
                Builders<Client>.Update.Set(c => c.WinBackEmailSentAt, (DateTime?)null));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to clear win-back throttle for client of attendance {ClientId}", clientId);
        }
    }

    /// <summary>
    /// Fetch decrypted Stripe configuration from the database.
    /// Called on every Stripe-touching code path so key rotations and
    /// enable/disable toggles take effect without a server restart.
    /// </summary>
    private Task<StripeConfigResult> GetStripeAsync() => _settingsService.GetDecryptedStripeConfigAsync();

    /// <summary>
    /// Billable total for a session, honouring the fixed private-duo price. A PRIVATE
    /// session booked for 2 (a Duo Class) bills the flat <paramref name="privateDuoPrice"/>
    /// instead of 2x the drop-in; everything else is dropIn * seats.
    /// </summary>
    public static decimal DuoAwareTotal(string? format, decimal dropIn, int seats, decimal privateDuoPrice)
    {
        if (seats < 1) seats = 1;
        if (format == "PRIVATE" && seats == 2 && privateDuoPrice > 0m) return privateDuoPrice;
        return dropIn * seats;
    }

    public async Task<PriceQuote> QuotePriceAsync(
        string sessionFormat,
        string paymentMethod,
        decimal? customSessionFee = null,
        int quantity = 1,
        string? clientId = null,
        decimal promoDiscount = 0m)
    {
        // Defensive clamps:
        //   • Private classes are 1-seat, EXCEPT a "Duo Class" (SPM-98) which seats 2
        //     in the same private session (booker pays for both); cap PRIVATE at 2 so a
        //     malicious or buggy client cannot bill more than a duo.
        //   • quantity ≤ 0 is meaningless; treat as 1.
        if (quantity <= 0) quantity = 1;
        if (sessionFormat == "PRIVATE" && quantity > 2) quantity = 2;

        // Deposit % and session pricing are admin-owned — no appsettings fallbacks.
        var settings = await _settingsService.GetAsync();
        var depositPct = settings.DepositPercentage;
        var feePct = paymentMethod.StartsWith("STRIPE_", StringComparison.Ordinal) ? settings.OnlinePaymentFeePercentage : 0m;

        // customSessionFee must always be supplied by the caller (sourced from
        // CalendarSession.DropInPrice which is snapshotted from the ClassBlueprint).
        // A null here means the caller forgot to pass it — surface a clear error
        // rather than silently quoting the wrong price.
        if (customSessionFee is null)
            throw new InvalidOperationException(
                "PAYMENT.MISSING_SESSION_FEE — customSessionFee is required. " +
                "Pass CalendarSession.DropInPrice when calling QuotePriceAsync.");

        var sessionFee = customSessionFee.Value;

        // Total billable for this quote is sessionFee * quantity. For STRIPE_FULL and
        // PAY_AT_STUDIO the customer pays this in full one way or another. For
        // STRIPE_DEPOSIT the deposit is taken on the total and the remainder is
        // collected at the studio. PACKAGE_CREDIT pays zero today and deducts N credits at check-in.
        var billableTotal = DuoAwareTotal(sessionFormat, sessionFee, quantity, settings.PrivateDuoPrice);

        // Booking-page promo (e.g. bring-a-friend one free seat) — subtract the
        // discount from the billable total, clamped so it can never go negative.
        var appliedDiscount = Math.Clamp(promoDiscount, 0m, billableTotal);
        billableTotal -= appliedDiscount;

        var quote = new PriceQuote
        {
            SessionFee = sessionFee,
            DepositPercentage = depositPct,
            FeePercentage = feePct,
            Currency = Currency,
            Quantity = quantity,
            PromoDiscount = appliedDiscount,
        };

        switch (paymentMethod)
        {
            case "PACKAGE_CREDIT":
                quote.AmountDueNow = 0;
                quote.AmountDueAtStudio = 0;
                break;
            case "SEPAY_DEPOSIT":
            case "PAYOS_DEPOSIT":
            case "STRIPE_DEPOSIT":
            {
                var baseDeposit = Math.Round(billableTotal * depositPct / 100m);
                var fee = feePct > 0 ? Math.Round(baseDeposit * feePct / 100m) : 0m;
                quote.FeeAmount = fee;
                quote.AmountDueNow = baseDeposit + fee;
                quote.AmountDueAtStudio = billableTotal - baseDeposit; // remaining is base, no extra fee
                break;
            }
            case "SEPAY_FULL":
            case "PAYOS_FULL":
            case "STRIPE_FULL":
            {
                var fee = feePct > 0 ? Math.Round(billableTotal * feePct / 100m) : 0m;
                quote.FeeAmount = fee;
                quote.AmountDueNow = billableTotal + fee;
                quote.AmountDueAtStudio = 0;
                break;
            }
            case "PAY_AT_STUDIO":
                quote.AmountDueNow = 0;
                quote.AmountDueAtStudio = billableTotal;
                break;
            default:
                throw new ArgumentException($"Unknown payment method: {paymentMethod}");
        }

        // Upsell suggestions — only attached on the PRIMARY quote call (typically
        // STRIPE_FULL) the frontend uses. The frontend can call this once per
        // method but `Upsells` will be identical across them, so we leave the
        // duplicate work to the caller's choice.
        quote.Upsells = await BuildUpsellSuggestionsAsync(sessionFormat, sessionFee, clientId, settings);

        return quote;
    }

    /// <summary>
    /// Compute the admin-configured upsell suggestion for a quote.
    /// Returns a single-item list when a product has been pinned for the session
    /// format and the customer is eligible; otherwise returns an empty list.
    ///
    /// Empty list when:
    ///   • <see cref="GlobalSettings.EnableCheckoutPackageUpsell"/> is off, OR
    ///   • No product ID is pinned for the session's format, OR
    ///   • The pinned product no longer exists / is inactive, OR
    ///   • The customer already owns an active package and
    ///     <see cref="GlobalSettings.UpsellHideForActivePackageHolders"/> is true.
    /// </summary>
    private async Task<List<UpsellSuggestion>> BuildUpsellSuggestionsAsync(
        string sessionFormat,
        decimal dropInPrice,
        string? clientId,
        GlobalSettings settings)
    {
        if (!settings.EnableCheckoutPackageUpsell) return new List<UpsellSuggestion>();

        // Pick the pinned product ID for this session format.
        var pinnedId = sessionFormat switch
        {
            "PRIVATE" => settings.UpsellPackageIdPrivate,
            "MIXED"   => settings.UpsellPackageIdMixed,
            _         => settings.UpsellPackageIdGroup, // GROUP and anything else
        };

        if (string.IsNullOrWhiteSpace(pinnedId)) return new List<UpsellSuggestion>();

        // Hide-when-owner check.
        if (settings.UpsellHideForActivePackageHolders && !string.IsNullOrWhiteSpace(clientId))
        {
            var ownsActive = await _clientPackages
                .Find(p => p.ClientId == clientId
                           && p.Status == "ACTIVE"
                           && p.CreditsRemaining > 0
                           && (p.ExpiryDate == null || p.ExpiryDate > DateTime.UtcNow))
                .AnyAsync();
            if (ownsActive) return new List<UpsellSuggestion>();
        }

        // Load the pinned product. Never surface a product hidden from the
        // online shop as the checkout upsell.
        var product = await _products
            .Find(p => p.Id == pinnedId && p.IsActive && p.Type == "PACKAGE" && p.Credits > 0 && !p.HiddenFromOnline)
            .FirstOrDefaultAsync();

        if (product == null) return new List<UpsellSuggestion>();

        var perClass = Math.Round(product.BasePrice / product.Credits);
        var savingsPct = dropInPrice > 0
            ? (int)Math.Round((dropInPrice - perClass) * 100m / dropInPrice)
            : 0;

        return new List<UpsellSuggestion>
        {
            new UpsellSuggestion
            {
                ProductId       = product.Id ?? "",
                Name            = product.Name,
                Description     = product.Description,
                FormatRestriction = product.FormatRestriction ?? "NONE",
                BasePrice       = product.BasePrice,
                Credits         = product.Credits,
                ValidityDays    = product.ValidityDays,
                PricePerClass   = perClass,
                SavingsPercentage = savingsPct,
            }
        };
    }

    /// <summary>
    /// BOGO ("Buy 1 Get 1 Free") reward: when a booking made with the BOGO offer
    /// is confirmed, grant the client one free GROUP class credit valid 7 days.
    /// Idempotent-ish — fires once at the RESERVED→BOOKED transition. Best-effort:
    /// never throws into the booking flow.
    /// </summary>
    private async Task GrantBogoCreditIfEligibleAsync(Attendance? attendance)
    {
        try
        {
            if (attendance is null) return;
            if (!string.Equals(attendance.PromoCode, "BOGO", StringComparison.OrdinalIgnoreCase)) return;
            if (string.IsNullOrWhiteSpace(attendance.ClientId)) return;
            // Guard against a duplicate grant if this transition runs twice.
            var already = await _clientPackages
                .Find(p => p.ClientId == attendance.ClientId && p.SourceNote == "BOGO:" + attendance.Id)
                .AnyAsync();
            if (already) return;

            await _clientPackages.InsertOneAsync(new ClientPackage
            {
                ClientId = attendance.ClientId,
                Format = "GROUP",
                TotalCredits = 1,
                CreditsUsed = 0,
                CreditsRemaining = 1,
                ActivationDate = DateTime.UtcNow,
                ExpiryDate = DateTime.UtcNow.AddDays(7),
                Status = "ACTIVE",
                FractionalValuePerClass = 0m,
                SourceNote = "BOGO:" + attendance.Id,
            });
        }
        catch { /* analytics/reward must never break a booking */ }
    }

    private static void RequireBookingOwner(Attendance attendance, bool allowGuests, string? clientId, string? token)
    {
        if (string.IsNullOrEmpty(clientId)
            ? !allowGuests || string.IsNullOrEmpty(token) || token != attendance.GuestCheckoutToken
            : attendance.ClientId != clientId)
            throw new UnauthorizedAccessException();
    }

    public async Task<PaymentIntentResult> CreateIntentAsync(string attendanceId, string paymentMethod,
        string? clientId = null, string? guestToken = null)
    {
        var scope = "booking:" + attendanceId;
        await using var gate = await PaymentLock.TakeAsync(_db, scope);
        var settings = await _settingsService.GetAsync();
        var attendance = await _attendances.Find(a => a.Id == attendanceId).FirstOrDefaultAsync()
            ?? throw new Exception("Booking not found.");
        var session = await _sessions.Find(s => s.Id == attendance.CalendarSessionId).FirstOrDefaultAsync()
            ?? throw new Exception("Session not found.");

        RequireBookingOwner(attendance, settings.AllowGuestCheckout, clientId, guestToken);
        if (string.IsNullOrEmpty(clientId) && paymentMethod == "PACKAGE_CREDIT")
            throw new UnauthorizedAccessException();
        // A webhook can finish the original payment while the customer is choosing another method.
        if (attendance.Status == "BOOKED" && attendance.PaymentMethod is "PAYOS_FULL" or "PAYOS_DEPOSIT" or "SEPAY_FULL" or "SEPAY_DEPOSIT")
        {
            var settled = await Orders.Find(o => o.Scope == scope && o.ClientId == attendance.ClientId &&
                o.Status == "PAID" && (o.Provider == "PAYOS" || o.Provider == "SEPAY")).FirstOrDefaultAsync();
            if (settled != null && attendance.PaymentMethod == settled.Provider + "_" + settled.Purpose)
                return new() { Amount = settled.Amount, Link = Present(settled), ConfirmedPaymentMethod = attendance.PaymentMethod };
        }
        if (attendance.Status != "RESERVED" || session.Status != "SCHEDULED" || session.StartTime <= DateTime.UtcNow ||
            await _payments.Find(x => x.AttendanceId == attendanceId && x.PaymentMethod == "STRIPE").AnyAsync())
            throw new InvalidOperationException("PAYMENT.CHECK_BOOKING");
        if (paymentMethod is "PAYOS_FULL" or "PAYOS_DEPOSIT" or "SEPAY_FULL" or "SEPAY_DEPOSIT")
            paymentMethod = (_sePay == null ? "PAYOS_" : "SEPAY_") + paymentMethod[6..];
        if (paymentMethod switch {
            "PAYOS_DEPOSIT" or "SEPAY_DEPOSIT" => !settings.AllowPartialPayment,
            "PAYOS_FULL" or "SEPAY_FULL" => !settings.AllowFullPayment,
            "PACKAGE_CREDIT" => false,
            "PAY_AT_STUDIO" => !settings.AllowPayAtStudio,
            _ => true })
            throw new InvalidOperationException("PAYMENT.METHOD_DISABLED");

        var previous = await ActiveAsync(scope);
        if (previous != null)
        {
            // Closing the modal keeps its QR alive. A deliberate change of method must
            // settle that exact attempt under the same lock before taking another payment.
            if (previous.Status == "PENDING" && paymentMethod != previous.Provider + "_" + previous.Purpose)
                await CloseBookingQrAsync(previous, attendance);
            if (previous.Status == "PAID")
                return new() { Amount = previous.Amount, Link = Present(previous), ConfirmedPaymentMethod = previous.Provider + "_" + previous.Purpose };
            if (previous.Status == "PENDING" && paymentMethod == previous.Provider + "_" + previous.Purpose)
                return new() { Amount = previous.Amount, Link = Present(previous) };
            if (previous.Status is not ("CANCELLED" or "EXPIRED"))
                throw new InvalidOperationException("PAYMENT.REVIEW");
        }
        var expiry = attendance.CheckoutExpiresAt ??
            (attendance.ReservedAt ?? attendance.BookedAt).AddMinutes(settings.ReservationExpiryMinutes);
        if (expiry > session.StartTime) expiry = session.StartTime;
        if (expiry <= DateTime.UtcNow) throw new InvalidOperationException("PAYMENT.EXPIRED");

        // Resolve the drop-in price: prefer the session's snapshotted price, but
        // fall back to the blueprint's current price for sessions materialized before
        // the price was set (same fallback as PaymentController.Quote).
        var resolvedFee = session.DropInPrice;
        if (resolvedFee is null && !string.IsNullOrWhiteSpace(session.ClassBlueprintId))
        {
            var bp = await _blueprints.Find(b => b.Id == session.ClassBlueprintId).FirstOrDefaultAsync();
            if (bp != null) resolvedFee = bp.DropInPrice;
        }

        var quote = await QuotePriceAsync(
            session.Format,
            paymentMethod,
            customSessionFee: resolvedFee,
            quantity: Math.Max(1, attendance.Quantity),
            clientId: attendance.ClientId,
            promoDiscount: attendance.PromoDiscountAmount ?? 0m);

        if (paymentMethod is "PAYOS_DEPOSIT" or "PAYOS_FULL" or "SEPAY_DEPOSIT" or "SEPAY_FULL")
        {
            await RequireOnlineAsync();
            var order = NewOrder(scope, paymentMethod[6..], attendance.ClientId, quote.AmountDueNow, expiry);
            order.Gross = quote.AmountDueNow + quote.AmountDueAtStudio + quote.PromoDiscount;
            order.Discount = quote.PromoDiscount;
            order.Quantity = attendance.Quantity;
            order.AttendanceId = attendanceId;
            var claimed = await _attendances.UpdateOneAsync(a => a.Id == attendanceId && a.Status == "RESERVED" &&
                a.Quantity == attendance.Quantity && a.ReservedAt == attendance.ReservedAt,
                Builders<Attendance>.Update.Set(a => a.CheckoutExpiresAt, expiry).Set(a => a.PaymentMethod, paymentMethod)
                    .Set(a => a.AmountDueAtStudio, quote.AmountDueAtStudio));
            if (claimed.MatchedCount != 1) throw new InvalidOperationException("PAYMENT.RESERVATION_CHANGED");
            return new() { Amount = order.Amount, Link = await StartAsync(order), AmountDueAtStudio = quote.AmountDueAtStudio };
        }

        // Issue #3 / Hotfix 2026-05-17 — PACKAGE_CREDIT deducts at confirmation.
        // Previously this block did a read-only pre-flight and left the
        // actual deduction to check-in, which (a) never happened in code,
        // and (b) contradicted the studio's policy of "use credits up
        // while confirming/checking out". We now:
        //   1. Read all eligible wallets ordered by expiry (FIFO).
        //   2. Fail fast if the customer doesn't have `quantity` credits.
        //   3. Stamp the oldest-contributing wallet on the attendance so
        //      cancellation can find a refund target (refund itself walks
        //      the ledger for the full multi-wallet case).
        //   4. Delegate the actual atomic decrement to WalletService so
        //      the PackageLedgerLog entries are written in lock-step with
        //      the wallet state — the same code path admins use.
        if (paymentMethod == "PACKAGE_CREDIT")
        {
            var quantityNeeded = Math.Max(1, attendance.Quantity);

            // SPM-108: the pre-flight wallet read MUST match the wallet set
            // DeductCreditAsync actually decrements, otherwise the two can
            // disagree on the boundary case. A wallet with its LAST credit(s)
            // has Status == "LOW_BALANCE" (set by DeductCreditAsync once
            // CreditsRemaining <= 2), NOT "ACTIVE". The previous inline filter
            // here only accepted "ACTIVE", so a customer's final credit was
            // invisible to this pre-flight: totalCredits came back 0, this
            // method threw INSUFFICIENT_CREDITS, and the attendance was left
            // stranded in RESERVED (never promoted to BOOKED, no credit spent).
            // Delegate to the canonical active-wallet query (ACTIVE +
            // LOW_BALANCE, expiry-aware, FIFO-sorted) — the exact same query
            // DeductCreditAsync walks — so the two stay in lock-step.
            // Duo Private packages — a PRIVATE booking for 2 seats prefers a dedicated
            // DUO-format package (1 credit) over 2 credits from a regular PRIVATE
            // package. Every other format/quantity resolves to itself unchanged.
            // The pre-flight read below and the DeductCreditAsync call MUST both use
            // this resolved (format, quantity) so they never disagree (SPM-108 lesson).
            (var creditFormat, quantityNeeded) = await _walletService
                .ResolveBookingCreditBucketAsync(attendance.ClientId, session.Format, quantityNeeded);

            var activeWallets = (await _walletService
                .GetActivePackagesForClientAsync(attendance.ClientId, creditFormat))
                .ToList();
            var totalCredits = activeWallets.Sum(p => p.CreditsRemaining);
            if (totalCredits < quantityNeeded)
                throw new InvalidOperationException(
                    $"BOOKING.INSUFFICIENT_CREDITS — {quantityNeeded} credit(s) required but only {totalCredits} available.");

            // Pick the oldest-expiring wallet as the "primary" refund target.
            // WalletService.RefundCreditByAttendanceAsync walks the ledger
            // so a deduction that spans more than one wallet is still fully
            // reversed on cancel; this field is just a fast-path hint and a
            // legacy compatibility shim for existing single-wallet refund code.
            // Order by soonest-expiring first; never-expiring (null) wallets sort
            // last so an open-ended package isn't burned before a dated one.
            var primaryWallet = activeWallets
                .OrderBy(p => p.ExpiryDate ?? DateTime.MaxValue)
                .First();

            var deducted = await _walletService.DeductCreditAsync(
                attendance.ClientId,
                creditFormat,
                attendanceId,
                quantityNeeded);
            if (!deducted)
                throw new InvalidOperationException(
                    "BOOKING.CREDIT_DEDUCTION_FAILED — wallet state changed during checkout, please retry.");

            // Persist payment method + amounts + the wallet hint in a single
            // round-trip so we don't leave an attendance with a missing
            // PackageInstanceId if the next write fails.
            var creditUpdate = Builders<Attendance>.Update
                .Set(a => a.PaymentMethod, paymentMethod)
                .Set(a => a.AmountPaid, 0m)
                .Set(a => a.AmountDueAtStudio, quote.AmountDueAtStudio)
                .Set(a => a.PackageInstanceId, primaryWallet.Id);
            await _attendances.UpdateOneAsync(a => a.Id == attendanceId, creditUpdate);

            await _audit.LogAsync(
                action: "PACKAGE_CREDIT_DEDUCTED",
                entityType: "Attendance",
                entityId: attendanceId,
                after: new
                {
                    attendance.ClientId,
                    Format = session.Format,
                    Quantity = quantityNeeded,
                    PrimaryWalletId = primaryWallet.Id
                });
        }
        else
        {
            // Non-PACKAGE_CREDIT methods persist the chosen method + the studio
            // balance. AmountPaid stays 0 here: for Stripe the money hasn't been
            // charged yet (it's set to the real charged amount in MarkSucceededAsync
            // on payment success), and for PAY_AT_STUDIO nothing is paid online.
            // Setting it to AmountDueNow up-front stamped a phantom "deposit paid"
            // on bookings the customer later abandoned at checkout.
            var attUpdate = Builders<Attendance>.Update
                .Set(a => a.PaymentMethod, paymentMethod)
                .Set(a => a.AmountPaid, 0m)
                .Set(a => a.AmountDueAtStudio, quote.AmountDueAtStudio);
            await _attendances.UpdateOneAsync(a => a.Id == attendanceId, attUpdate);
        }

        // No charge needed for credit-only or studio-only flows
        if (quote.AmountDueNow == 0)
        {
            // Non-payment path: create a SUCCEEDED record for traceability and confirm booking
            var record = new PaymentRecord
            {
                AttendanceId = attendanceId,
                ClientId = attendance.ClientId,
                PaymentType = paymentMethod == "PACKAGE_CREDIT" ? "FULL" : "STUDIO_BALANCE",
                PaymentMethod = paymentMethod == "PACKAGE_CREDIT" ? "CREDIT" : "STUDIO",
                Amount = 0,
                Currency = Currency,
                Status = "SUCCEEDED",
                PaidAt = DateTime.UtcNow
            };
            await _payments.InsertOneAsync(record);

            // Promote RESERVED → BOOKED
            await _attendances.UpdateOneAsync(a => a.Id == attendanceId,
                Builders<Attendance>.Update.Set(a => a.Status, "BOOKED"));

            // NOTE: BOGO free credit is deliberately NOT granted here. This path is
            // the zero-online-amount confirm (PACKAGE_CREDIT / PAY_AT_STUDIO) — no
            // money has changed hands for a pay-at-studio booking yet. The reward
            // is issued only once the first class is actually PAID: on Stripe
            // success (MarkSucceededAsync) or when reception collects the
            // at-studio payment (SchedulingService.CollectStudioPaymentAsync).

            // P4-S04 — non-Stripe payment path (PACKAGE_CREDIT / PAY_AT_STUDIO).
            await _audit.LogAsync(
                action: "PAYMENT_CREATED",
                entityType: "PaymentRecord",
                entityId: record.Id!,
                after: new { record.AttendanceId, record.PaymentMethod, record.PaymentType, record.Amount, record.Status });

            // ── Create invoice for PACKAGE_CREDIT bookings ──────────────────
            // PAY_AT_STUDIO does NOT get an invoice yet — only when marked CHECKED_IN.
            if (paymentMethod == "PACKAGE_CREDIT")
            {
                await CreateCreditInvoiceAsync(attendance, session);
            }

            // P5-PWA — ping admins/managers (zero-amount payments are still a meaningful event
            // because they represent a credit redemption or studio-balance booking finalisation).
            FireAndForgetPaymentPush(record, attendance, paymentMethod);

            // P5-PWA — the attendance just transitioned RESERVED → BOOKED, so this
            // is the correct moment for the "New booking" push to the instructor +
            // admins. (Previously this fired from BookingController.ReserveSpot,
            // which produced false positives for customers who abandoned checkout.)
            FireAndForgetBookingPush(attendance, session);

            // P5-S01 — Booking confirmation email. Only fire now that the
            // status is definitively BOOKED (not RESERVED).
            FireAndForgetBookingEmail(attendance, session);

            return new PaymentIntentResult
            {
                PaymentIntentId = $"local_{record.Id}",
                Amount = 0,
                Currency = Currency,
                SessionFee = quote.SessionFee,
                FeeAmount = quote.FeeAmount,
                FeePercentage = quote.FeePercentage,
                AmountDueAtStudio = quote.AmountDueAtStudio,
            };
        }

        throw new InvalidOperationException("PAYMENT.METHOD_DISABLED");
    }

    public async Task<WebhookOutcome> HandleWebhookAsync(string payload, string signatureHeader)
    {
        // Fetch live Stripe config from DB for webhook verification.
        var stripe = await GetStripeAsync();

        // The cutover disables creation only. Existing sessions still need authenticated callbacks.
        if (string.IsNullOrWhiteSpace(stripe.WebhookSecret)) return WebhookOutcome.Disabled;

        Event stripeEvent;
        try
        {
            // throwOnApiVersionMismatch: false — Stripe events arrive formatted with the studio's account
            // default API version, which may not match Stripe.net's compiled-against version. The signature
            // is what matters for security; the version mismatch is informational, not actionable.
            stripeEvent = EventUtility.ConstructEvent(payload, signatureHeader, stripe.WebhookSecret, throwOnApiVersionMismatch: false);
        }
        catch (StripeException ex)
        {
            _logger.LogWarning(ex, "Stripe webhook signature verification failed.");
            return WebhookOutcome.BadSignature;
        }
        catch (Exception ex)
        {
            // Malformed / unparseable payload — treat as a bad request (400) rather
            // than letting it bubble to a 500, which would make Stripe hammer the
            // endpoint with retries. Real Stripe events always parse cleanly.
            _logger.LogWarning(ex, "Stripe webhook payload could not be parsed.");
            return WebhookOutcome.BadSignature;
        }

        // Idempotency: short-circuit on already-processed event ids. The unique index gives us a second line of defence;
        // see the catch on duplicate-key insertion further down for the race-window case.
        var alreadyProcessed = await _processedEvents.Find(e => e.EventId == stripeEvent.Id).AnyAsync();
        if (alreadyProcessed)
        {
            _logger.LogInformation("Stripe event {EventId} ({EventType}) already processed — skipping replay.", stripeEvent.Id, stripeEvent.Type);
            return WebhookOutcome.Replayed;
        }

        // Apply side-effects per event type. Whitelist of supported events:
        var sideEffectApplied = false;
        string? relatedObjectId = null;

        switch (stripeEvent.Type)
        {
            case "payment_intent.succeeded":
            {
                if (stripeEvent.Data.Object is PaymentIntent intent)
                {
                    relatedObjectId = intent.Id;

                    await LegacyAsync(intent.Id, null, intent.Status == "succeeded" && intent.AmountReceived == intent.Amount,
                        intent.Amount, intent.Currency, intent.Metadata);
                    sideEffectApplied = true;
                }
                break;
            }
            case "payment_intent.payment_failed":
            {
                if (stripeEvent.Data.Object is PaymentIntent intent)
                {
                    relatedObjectId = intent.Id;
                    await _payments.UpdateOneAsync(
                        p => p.StripePaymentIntentId == intent.Id && p.Status == "PENDING" && p.PaymentMethod == "STRIPE",
                        Builders<PaymentRecord>.Update.Set(p => p.Status, "FAILED"));
                    _logger.LogInformation("Stripe webhook processed payment_intent.payment_failed {PaymentIntentId}.", intent.Id);
                    sideEffectApplied = true;
                }
                break;
            }
            case "checkout.session.completed":
            {
                // Embedded Checkout finaliser (server-side backup for the client
                // onComplete). Reuses the same idempotent finalisation.
                if (stripeEvent.Data.Object is Stripe.Checkout.Session sess)
                {
                    relatedObjectId = sess.Id;
                    await LegacyAsync(sess.PaymentIntentId, sess.Id, sess.PaymentStatus == "paid" && sess.Mode == "payment",
                        sess.AmountTotal ?? 0, sess.Currency, sess.Metadata);
                    sideEffectApplied = true;
                }
                break;
            }
            default:
                _logger.LogInformation("Stripe webhook received unsupported event type {EventType} ({EventId}). Acknowledged but no side effect.", stripeEvent.Type, stripeEvent.Id);
                break;
        }

        if (!sideEffectApplied)
        {
            // Spec footprint: don't dedupe events we didn't act on, so a future slice that handles them isn't blocked
            // by this server's earlier silent-ack. The controller still returns 200 so Stripe doesn't retry.
            return WebhookOutcome.UnsupportedEvent;
        }

        // Persist the dedup row. If two simultaneous deliveries race past the AnyAsync() check above, the unique
        // index ensures only one InsertOneAsync wins; the loser sees DuplicateKey and we treat it as a replay.
        try
        {
            await _processedEvents.InsertOneAsync(new StripeProcessedEvent
            {
                EventId = stripeEvent.Id,
                EventType = stripeEvent.Type,
                ProcessedAt = DateTime.UtcNow,
                RelatedObjectId = relatedObjectId
            });
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            _logger.LogInformation("Race-detected: Stripe event {EventId} was processed concurrently by another delivery.", stripeEvent.Id);
            return WebhookOutcome.Replayed;
        }

        return WebhookOutcome.Processed;
    }

    public async Task<PaymentRecord?> GetByAttendanceIdAsync(string attendanceId)
    {
        return await _payments
            .Find(p => p.AttendanceId == attendanceId)
            .SortByDescending(p => p.CreatedAt)
            .FirstOrDefaultAsync();
    }

    /// <summary>
    /// P5-PWA — fire-and-forget PaymentReceived push to Admin + Manager. Tag
    /// is per-payment-record so the OS-level collapse de-dupes if a webhook
    /// re-fires before <see cref="StripeProcessedEvent"/> dedup catches it.
    /// </summary>
    private void FireAndForgetPaymentPush(PaymentRecord record, Attendance? attendance, string paymentMethod)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var who = attendance?.ClientName ?? "a customer";
                var amountStr = record.Amount > 0
                    ? $"{record.Currency} {record.Amount:N0}"
                    : "Booking finalised";
                var payload = new PushPayload
                {
                    Title = "💰 Payment received",
                    Body  = $"{amountStr} · {who} · {paymentMethod}",
                    Icon  = "/icons/icon-192.png",
                    Badge = "/icons/icon-192.png",
                    Url   = attendance is null ? "/admin/payments" : $"/admin/payments?attendance={attendance.Id}",
                    Tag   = $"payment-{record.Id}",
                };
                await _notifications.PublishToRolesAsync(
                    new[] { "Admin", "Manager", "Owner" },
                    NotificationCategory.PaymentReceived,
                    payload);
            }
            catch { /* publisher already logs */ }
        });
    }

    /// <summary>
    /// P5-PWA — fire-and-forget "New booking" push to the instructor of
    /// the session + studio Admin/Manager roles. Called the moment an
    /// attendance is promoted from RESERVED → BOOKED, which is the
    /// definitive "the booking is real" signal (previously this fired
    /// from <c>BookingController.ReserveSpot</c>, but reservations can be
    /// abandoned mid-checkout, leading to false-positive notifications).
    /// </summary>
    private void FireAndForgetBookingPush(Attendance attendance, CalendarSession session)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var startLocal = StudioTime.Local(session.StartTime).ToString("ddd HH:mm");
                var who = string.IsNullOrWhiteSpace(attendance.ClientName)
                    ? "A client"
                    : attendance.ClientName;
                var payload = new PushPayload
                {
                    Title = "✨ New booking",
                    Body  = $"{who} — {session.ClassName} · {startLocal}",
                    Icon  = "/icons/icon-192.png",
                    Badge = "/icons/icon-192.png",
                    Url   = $"/admin/calendar?session={session.Id}",
                    // Per-attendance tag, not per-session, so two confirmed
                    // bookings in the same class don't collapse into one.
                    Tag   = $"booking-{attendance.Id}",
                };

                // 1. The instructor for this session (if the Staff row links
                //    back to a login User — UserStaffLinker resolves this on boot).
                if (!string.IsNullOrWhiteSpace(session.InstructorId))
                {
                    var instructor = await _staff.Find(s => s.Id == session.InstructorId).FirstOrDefaultAsync();
                    if (instructor is not null && !string.IsNullOrWhiteSpace(instructor.UserId))
                    {
                        await _notifications.PublishAsync(
                            instructor.UserId, NotificationCategory.NewBooking, payload);
                    }
                }

                // 2. Studio admins + managers always get notified.
                await _notifications.PublishToRolesAsync(
                    new[] { "Admin", "Manager", "Owner" }, NotificationCategory.NewBooking, payload);
            }
            catch { /* publisher already logs */ }
        });
    }

    /// <summary>
    /// P5-S01 — fire-and-forget booking confirmation email to the customer.
    /// Called at the exact RESERVED → BOOKED transition so the customer only
    /// receives the email when their booking is definitively confirmed (not
    /// at the speculative RESERVED stage).
    /// </summary>
    private void FireAndForgetBookingEmail(Attendance attendance, CalendarSession session)
    {
        if (string.IsNullOrWhiteSpace(attendance.ClientEmail)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                // Guests (no linked customer account) get the variant with an
                // account-creation CTA; registered customers get the standard email.
                var hasAccount = !string.IsNullOrWhiteSpace(attendance.ClientId)
                    && await _accounts.Find(a => a.ClientId == attendance.ClientId).AnyAsync();

                if (hasAccount)
                {
                    await _emailService.SendBookingConfirmationAsync(
                        attendance.ClientEmail,
                        attendance.ClientName ?? "Customer",
                        attendance.BookingReference,
                        session.ClassName,
                        session.InstructorName,
                        session.StartTime,
                        session.Format,
                        session.EndTime);
                }
                else
                {
                    await _emailService.SendGuestBookingConfirmationAsync(
                        attendance.ClientEmail,
                        attendance.ClientName ?? "Customer",
                        attendance.BookingReference,
                        session.ClassName,
                        session.InstructorName,
                        session.StartTime,
                        session.Format,
                        attendance.ClientPhone,
                        session.EndTime);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Failed to send booking confirmation email for attendance {AttendanceId}",
                    attendance.Id);
            }
        });
    }

    // The class was paid for when the package was sold. Keep its invoice at
    // zero so this redemption cannot count as a second sale.
    private async Task CreateCreditInvoiceAsync(Attendance attendance, CalendarSession session)
    {
        if (await _invoices.Find(i => i.Lines.Any(l => l.AttendanceId == attendance.Id)).AnyAsync()) return;
        await _invoiceService.CreateInvoiceAsync(new SoulPilates.Core.Entities.Invoice
        {
            ClientId = attendance.ClientId,
            Notes = $"Online booking (package credit): {session.ClassName} on {StudioTime.Local(session.StartTime):yyyy-MM-dd HH:mm}",
            PaymentMethod = "CREDIT",
            Lines = [new InvoiceLine
            {
                ProductId = session.ClassBlueprintId ?? session.Id!,
                Quantity = Math.Max(1, attendance.Quantity),
                AttendanceId = attendance.Id,
                CalendarSessionId = attendance.CalendarSessionId,
                ProductTypeSnapshot = "CLASS"
            }]
        });
    }
}
