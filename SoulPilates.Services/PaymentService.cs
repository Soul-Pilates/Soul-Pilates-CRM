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

/// <summary>
/// Stripe-backed payment processing for booking deposits and full payments.
/// Implements the "guarantee your spot" deposit model.
///
/// Stripe configuration is read from the database (GlobalSettings) at runtime,
/// not from appsettings.json. Keys are stored AES-256 encrypted and decrypted
/// on demand. Currency is permanently VND.
///
/// Behavior when Stripe is not configured:
///   - QuotePriceAsync still works (returns calculated amounts).
///   - CreateIntentAsync returns a stub/mock client_secret (development mode).
///   - HandleWebhookAsync rejects with false.
/// </summary>
public class PaymentService : IPaymentService
{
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
    private readonly IMongoCollection<SoulPilates.Core.Entities.Product> _products;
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
        IEmailService emailService)
    {
        _payments = db.GetCollection<PaymentRecord>("PaymentRecords");
        _attendances = db.GetCollection<Attendance>("Attendances");
        _sessions = db.GetCollection<CalendarSession>("CalendarSessions");
        _blueprints = db.GetCollection<ClassBlueprint>("ClassBlueprints");
        _processedEvents = db.GetCollection<StripeProcessedEvent>("StripeProcessedEvents");
        _staff = db.GetCollection<Staff>("Staff");
        _products = db.GetCollection<SoulPilates.Core.Entities.Product>("Products");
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
    /// Ensure <see cref="StripeConfiguration.ApiKey"/> is set to the current
    /// database-stored secret key before making any Stripe SDK call.
    /// </summary>
    private void EnsureStripeApiKey(StripeConfigResult cfg)
    {
        if (!string.IsNullOrWhiteSpace(cfg.SecretKey))
            StripeConfiguration.ApiKey = cfg.SecretKey;
    }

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
        var feePct = settings.OnlinePaymentFeePercentage;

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
            case "STRIPE_DEPOSIT":
            {
                var baseDeposit = Math.Round(billableTotal * depositPct / 100m);
                var fee = feePct > 0 ? Math.Round(baseDeposit * feePct / 100m) : 0m;
                quote.FeeAmount = fee;
                quote.AmountDueNow = baseDeposit + fee;
                quote.AmountDueAtStudio = billableTotal - baseDeposit; // remaining is base, no extra fee
                break;
            }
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

    public async Task<PaymentIntentResult> CreateIntentAsync(string attendanceId, string paymentMethod)
    {
        var attendance = await _attendances.Find(a => a.Id == attendanceId).FirstOrDefaultAsync()
            ?? throw new Exception("Booking not found.");
        var session = await _sessions.Find(s => s.Id == attendance.CalendarSessionId).FirstOrDefaultAsync()
            ?? throw new Exception("Session not found.");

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
            clientId: attendance.ClientId);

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
                await CreateBookingInvoiceAsync(
                    attendance, session, quote.SessionFee, quote.SessionFee, "CREDIT");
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
                ClientSecret = "",
                Amount = 0,
                Currency = Currency,
                PublishableKey = "", // No publishable key needed for zero-amount local payments
                SessionFee = quote.SessionFee,
                FeeAmount = quote.FeeAmount,
                FeePercentage = quote.FeePercentage,
                AmountDueAtStudio = quote.AmountDueAtStudio,
            };
        }

        // Stripe path — fetch live config from database
        var stripe = await GetStripeAsync();

        if (!stripe.Enabled || string.IsNullOrWhiteSpace(stripe.SecretKey))
        {
            // Development / preview mode — return a mock secret so the UI flow can be tested.
            var mock = new PaymentRecord
            {
                AttendanceId = attendanceId,
                ClientId = attendance.ClientId,
                PaymentType = paymentMethod == "STRIPE_DEPOSIT" ? "DEPOSIT" : "FULL",
                PaymentMethod = "STRIPE",
                Amount = quote.AmountDueNow,
                Currency = Currency,
                Status = "PENDING",
                StripePaymentIntentId = $"pi_mock_{Guid.NewGuid():N}"
            };
            await _payments.InsertOneAsync(mock);

            return new PaymentIntentResult
            {
                PaymentIntentId = mock.StripePaymentIntentId!,
                ClientSecret = $"{mock.StripePaymentIntentId}_secret_mock",
                Amount = quote.AmountDueNow,
                Currency = Currency,
                PublishableKey = stripe.PublishableKey,
                SessionFee = quote.SessionFee,
                FeeAmount = quote.FeeAmount,
                FeePercentage = quote.FeePercentage,
                AmountDueAtStudio = quote.AmountDueAtStudio,
            };
        }

        // Real Stripe call: amount is in the smallest unit. For VND (zero-decimal) it's whole; for USD it's cents.
        EnsureStripeApiKey(stripe);
        var amountForStripe = IsZeroDecimalCurrency(Currency)
            ? (long)quote.AmountDueNow
            : (long)(quote.AmountDueNow * 100);

        // Embedded Stripe Checkout Session — the cleaner, Stripe-designed form.
        // The booking metadata rides on the underlying PaymentIntent so the
        // existing webhook + MarkSucceededAsync finalisation path is unchanged.
        var metadata = new System.Collections.Generic.Dictionary<string, string>
        {
            { "kind", "attendance_booking" },
            { "attendanceId", attendanceId },
            { "paymentMethod", paymentMethod },
            { "bookingReference", attendance.BookingReference }
        };

        var sessionService = new Stripe.Checkout.SessionService();
        var checkoutSession = await sessionService.CreateAsync(new Stripe.Checkout.SessionCreateOptions
        {
            UiMode = "embedded",
            Mode = "payment",
            // Stay on our page and drive the confirmation view ourselves via the
            // client onComplete handler (the webhook remains the authoritative finaliser).
            RedirectOnCompletion = "never",
            LineItems = new System.Collections.Generic.List<Stripe.Checkout.SessionLineItemOptions>
            {
                new()
                {
                    Quantity = 1,
                    PriceData = new Stripe.Checkout.SessionLineItemPriceDataOptions
                    {
                        Currency = Currency.ToLowerInvariant(),
                        UnitAmount = amountForStripe,
                        ProductData = new Stripe.Checkout.SessionLineItemPriceDataProductDataOptions
                        {
                            Name = string.IsNullOrWhiteSpace(session.ClassName)
                                ? "Soul Pilates booking"
                                : session.ClassName,
                        },
                    },
                },
            },
            PaymentIntentData = new Stripe.Checkout.SessionPaymentIntentDataOptions { Metadata = metadata },
            Metadata = metadata,
        });

        var dbRecord = new PaymentRecord
        {
            AttendanceId = attendanceId,
            ClientId = attendance.ClientId,
            PaymentType = paymentMethod == "STRIPE_DEPOSIT" ? "DEPOSIT" : "FULL",
            PaymentMethod = "STRIPE",
            Amount = quote.AmountDueNow,
            Currency = Currency,
            Status = "PENDING",
            // PaymentIntent id is null until the customer pays — keyed by session id,
            // backfilled on FinalizeCheckoutSessionAsync.
            StripePaymentIntentId = checkoutSession.PaymentIntentId,
            StripeCheckoutSessionId = checkoutSession.Id
        };
        await _payments.InsertOneAsync(dbRecord);

        return new PaymentIntentResult
        {
            PaymentIntentId = checkoutSession.PaymentIntentId,
            ClientSecret = checkoutSession.ClientSecret,
            UseEmbeddedCheckout = true,
            CheckoutSessionId = checkoutSession.Id,
            Amount = quote.AmountDueNow,
            Currency = Currency,
            PublishableKey = stripe.PublishableKey,
            SessionFee = quote.SessionFee,
            FeeAmount = quote.FeeAmount,
            FeePercentage = quote.FeePercentage,
            AmountDueAtStudio = quote.AmountDueAtStudio,
        };
    }

    public async Task<bool> MarkSucceededAsync(string paymentIntentId)
    {
        var record = await _payments.Find(p => p.StripePaymentIntentId == paymentIntentId).FirstOrDefaultAsync();
        if (record == null) return false;
        if (record.Status == "SUCCEEDED") return true;

        await _payments.UpdateOneAsync(p => p.Id == record.Id,
            Builders<PaymentRecord>.Update
                .Set(p => p.Status, "SUCCEEDED")
                .Set(p => p.PaidAt, DateTime.UtcNow));

        // Promote attendance from RESERVED → BOOKED and stamp the amount actually
        // paid online (deposit + fee, or full). This is the ONLY place AmountPaid
        // is set for Stripe flows — CreateIntentAsync no longer sets it up-front —
        // so abandoned checkouts never show a phantom deposit.
        await _attendances.UpdateOneAsync(a => a.Id == record.AttendanceId,
            Builders<Attendance>.Update
                .Set(a => a.Status, "BOOKED")
                .Set(a => a.AmountPaid, record.Amount));

        // P4-S04 — webhook-driven Stripe success. Captured at the service
        // layer (not the webhook controller) so MarkSucceededAsync remains the
        // single source of truth regardless of who triggered it.
        await _audit.LogAsync(
            action: "PAYMENT_SUCCEEDED",
            entityType: "PaymentRecord",
            entityId: record.Id!,
            metadata: new { paymentIntentId },
            after: new { record.AttendanceId, record.Amount, Status = "SUCCEEDED" });

        // ── Create invoice for online Stripe bookings ───────────────────────
        // STRIPE_FULL → PAID invoice. STRIPE_DEPOSIT → PARTIAL invoice.
        try
        {
            var attendance = await _attendances.Find(a => a.Id == record.AttendanceId).FirstOrDefaultAsync();
            await GrantBogoCreditIfEligibleAsync(attendance);
            if (attendance is not null && !string.IsNullOrWhiteSpace(attendance.CalendarSessionId))
            {
                var session = await _sessions.Find(s => s.Id == attendance.CalendarSessionId).FirstOrDefaultAsync();
                if (session is not null)
                {
                    var sessionFee = session.DropInPrice ?? 0m;
                    var totalClassValue = sessionFee * Math.Max(1, attendance.Quantity);

                    // Compute the online processing fee from admin settings.
                    var settingsForInvoice = await _settingsService.GetAsync();
                    var feePct = settingsForInvoice.OnlinePaymentFeePercentage;

                    // Base deposit or full amount (class value portion).
                    var baseAmountPaid = attendance.PaymentMethod == "STRIPE_DEPOSIT"
                        ? Math.Round(totalClassValue * settingsForInvoice.DepositPercentage / 100m)
                        : totalClassValue;

                    // Fee applied to whatever was charged online.
                    var feeAmount = feePct > 0 ? Math.Round(baseAmountPaid * feePct / 100m) : 0m;

                    // The payment amount includes the fee because TotalNet now
                    // includes it too (class value + fee = total revenue).
                    // For deposit: payment = baseDeposit + fee; balance = class - baseDeposit.
                    // For full:    payment = classValue + fee; balance = 0.
                    var amountPaid = baseAmountPaid + feeAmount;

                    await CreateBookingInvoiceAsync(
                        attendance, session, totalClassValue, amountPaid, "STRIPE", feeAmount);
                }
            }
        }
        catch (Exception ex)
        {
            // Invoice creation must not break the payment success path.
            _logger.LogWarning(ex, "Failed to create booking invoice for attendance linked to PaymentIntent {PaymentIntentId}.", paymentIntentId);
        }

        // P5-PWA — Stripe success path. Look up the attendance for client display name.
        try
        {
            var attendance = await _attendances.Find(a => a.Id == record.AttendanceId).FirstOrDefaultAsync();
            FireAndForgetPaymentPush(record, attendance, "STRIPE");

            // A confirmed Stripe booking is a genuine new booking — clear the
            // client's win-back throttle so a future lapse can be nudged again.
            await ClearWinBackThrottleAsync(attendance?.ClientId);

            // RESERVED → BOOKED transition is now real (Stripe confirmed) — emit
            // the "New booking" push to the instructor + admins.
            if (attendance is not null && !string.IsNullOrWhiteSpace(attendance.CalendarSessionId))
            {
                var session = await _sessions.Find(s => s.Id == attendance.CalendarSessionId).FirstOrDefaultAsync();
                if (session is not null)
                {
                    FireAndForgetBookingPush(attendance, session);
                    // P5-S01 — Booking confirmation email (Stripe path).
                    FireAndForgetBookingEmail(attendance, session);
                }
            }
        }
        catch { /* notifications must never break webhook idempotency */ }

        return true;
    }

    public async Task<bool> FinalizeCheckoutSessionAsync(string checkoutSessionId)
    {
        if (string.IsNullOrWhiteSpace(checkoutSessionId)) return false;

        var stripe = await GetStripeAsync();
        if (!stripe.Enabled || string.IsNullOrWhiteSpace(stripe.SecretKey)) return false;
        EnsureStripeApiKey(stripe);

        Stripe.Checkout.Session session;
        try
        {
            session = await new Stripe.Checkout.SessionService().GetAsync(checkoutSessionId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not retrieve Checkout Session {SessionId} for finalisation.", checkoutSessionId);
            return false;
        }

        // Never trust the caller — only finalise a session Stripe reports as paid.
        if (!string.Equals(session.PaymentStatus, "paid", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogInformation("Checkout Session {SessionId} not paid (payment_status={Status}); skipping finalise.",
                checkoutSessionId, session.PaymentStatus);
            return false;
        }

        var realPi = session.PaymentIntentId;
        if (string.IsNullOrWhiteSpace(realPi))
        {
            _logger.LogWarning("Checkout Session {SessionId} paid but has no PaymentIntent id.", checkoutSessionId);
            return false;
        }

        var kind = session.Metadata != null && session.Metadata.TryGetValue("kind", out var k) ? k : "";

        // Package purchase: the PaymentIntent carries invoiceId in its metadata.
        if (string.Equals(kind, "package_purchase", StringComparison.Ordinal))
            return await MarkInvoicePaidAsync(realPi);

        // Attendance booking: backfill the now-known PaymentIntent id onto the
        // pending PaymentRecord (keyed by session id) + the attendance, so
        // MarkSucceededAsync — which looks records up by PaymentIntent id — finalises.
        var pending = await _payments
            .Find(p => p.StripeCheckoutSessionId == checkoutSessionId)
            .FirstOrDefaultAsync();
        if (pending != null)
            await _payments.UpdateOneAsync(p => p.Id == pending.Id,
                Builders<PaymentRecord>.Update.Set(p => p.StripePaymentIntentId, realPi));

        var attendanceId = session.Metadata != null && session.Metadata.TryGetValue("attendanceId", out var aId) ? aId : pending?.AttendanceId;
        if (!string.IsNullOrWhiteSpace(attendanceId))
            await _attendances.UpdateOneAsync(a => a.Id == attendanceId,
                Builders<Attendance>.Update.Set(a => a.StripePaymentIntentId, realPi));

        return await MarkSucceededAsync(realPi);
    }

    public async Task<WebhookOutcome> HandleWebhookAsync(string payload, string signatureHeader)
    {
        // Fetch live Stripe config from DB for webhook verification.
        var stripe = await GetStripeAsync();

        // Spec: when Stripe is not enabled, surface 503 to Stripe so its retry queue makes the misconfig loud.
        if (!stripe.Enabled)
        {
            _logger.LogWarning("Stripe webhook hit but Stripe is disabled. Returning Disabled (controller maps to 503).");
            return WebhookOutcome.Disabled;
        }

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

                    // Route on the intent metadata `kind`. Legacy intents (created
                    // before Issue #2 wired in the discriminator) have no `kind`
                    // entry — default them to attendance_booking to preserve
                    // existing behaviour during deploy.
                    var kind = intent.Metadata != null && intent.Metadata.TryGetValue("kind", out var k) && !string.IsNullOrWhiteSpace(k)
                        ? k
                        : "attendance_booking";

                    if (kind == "package_purchase")
                    {
                        var marked = await MarkInvoicePaidAsync(intent.Id);
                        _logger.LogInformation("Stripe webhook processed payment_intent.succeeded (package_purchase) {PaymentIntentId} (marked={Marked}).", intent.Id, marked);
                    }
                    else
                    {
                        var marked = await MarkSucceededAsync(intent.Id);
                        _logger.LogInformation("Stripe webhook processed payment_intent.succeeded {PaymentIntentId} (marked={Marked}).", intent.Id, marked);
                    }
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
                        p => p.StripePaymentIntentId == intent.Id,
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
                    var ok = await FinalizeCheckoutSessionAsync(sess.Id);
                    _logger.LogInformation("Stripe webhook processed checkout.session.completed {SessionId} (finalised={Ok}).", sess.Id, ok);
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

    private static bool IsZeroDecimalCurrency(string currency)
    {
        // Per Stripe docs: VND, JPY, KRW, IDR, etc. are zero-decimal.
        return currency.ToUpperInvariant() switch
        {
            "VND" or "JPY" or "KRW" or "IDR" or "BIF" or "CLP" or "DJF" or "GNF" or "KMF"
                or "MGA" or "PYG" or "RWF" or "UGX" or "VUV" or "XAF" or "XOF" or "XPF" => true,
            _ => false
        };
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

    // ── Online Booking Invoice Creation ───────────────────────────────────────
    // Creates a linked Invoice (+ initial Payment) for an online class booking.
    // Idempotent: checks for an existing invoice linked to the attendance first.

    /// <summary>
    /// Creates an Invoice (and optionally a Payment) for an online class booking.
    /// Idempotent — if an invoice already exists for the attendance, this is a no-op.
    /// Called by CreateIntentAsync (PACKAGE_CREDIT) and MarkSucceededAsync (STRIPE).
    /// </summary>
    private async Task CreateBookingInvoiceAsync(
        Attendance attendance,
        CalendarSession session,
        decimal totalClassValue,
        decimal amountPaid,
        string paymentMethod,
        decimal onlineFeeAmount = 0m)
    {
        if (string.IsNullOrWhiteSpace(attendance.Id)) return;

        // Idempotency: check if an invoice already exists for this attendance.
        var existingInvoice = await _invoices.Find(
            Builders<SoulPilates.Core.Entities.Invoice>.Filter.ElemMatch(
                i => i.Lines,
                Builders<InvoiceLine>.Filter.Eq(l => l.AttendanceId, attendance.Id)
            )
        ).FirstOrDefaultAsync();

        if (existingInvoice != null) return; // already created (webhook + confirm race)

        var quantity = Math.Max(1, attendance.Quantity);

        // ── PACKAGE_CREDIT: invoice at 0đ ────────────────────────────────
        // The class fee was already collected when the package was purchased.
        // Recording the class value again would double-count revenue.
        // The POS does the same: when "Use credit" is checked, price = 0đ.
        var isCredit = paymentMethod == "CREDIT";
        var unitPrice = isCredit ? 0m : (totalClassValue / quantity);
        var invoiceNotes = isCredit
            ? $"Online booking (package credit): {session.ClassName} on {StudioTime.Local(session.StartTime):yyyy-MM-dd HH:mm}"
            : $"Online booking (Stripe): {session.ClassName} on {StudioTime.Local(session.StartTime):yyyy-MM-dd HH:mm}";

        var invoice = new SoulPilates.Core.Entities.Invoice
        {
            ClientId = attendance.ClientId,
            TotalDiscount = 0m,
            TotalTax = 0m,
            IssueDate = DateTime.UtcNow,
            Notes = invoiceNotes,
            PaymentMethod = paymentMethod, // "CREDIT" or "STRIPE"
            OnlineFeeAmount = onlineFeeAmount,
            Lines = new List<InvoiceLine>
            {
                new InvoiceLine
                {
                    ProductId = session.ClassBlueprintId ?? string.Empty,
                    Quantity = quantity,
                    UnitPrice = unitPrice,
                    LineDiscount = 0m,
                    AttendanceId = attendance.Id,
                    CalendarSessionId = attendance.CalendarSessionId,
                    ProductTypeSnapshot = "CLASS",
                }
            }
        };

        var created = await _invoiceService.CreateInvoiceAsync(invoice);

        // For Stripe payments, record the actual money collected.
        // STRIPE_FULL → PAID, STRIPE_DEPOSIT → PARTIAL.
        if (!isCredit && amountPaid > 0)
        {
            var payment = new Payment
            {
                AmountPaid = amountPaid,
                PaymentDate = DateTime.UtcNow,
                PaymentMethod = paymentMethod,
            };
            await _invoiceService.AddPaymentAsync(created.Id!, payment);
        }
        else if (isCredit)
        {
            // TotalNet is 0đ but CreateInvoiceAsync always initialises as UNPAID.
            // Flip to PAID directly — no Payment record because no money moved.
            await _invoices.UpdateOneAsync(
                i => i.Id == created.Id,
                Builders<SoulPilates.Core.Entities.Invoice>.Update.Set(i => i.Status, "PAID"));
        }

        _logger.LogInformation(
            "Created booking invoice {InvoiceNumber} for attendance {AttendanceId} (method={PaymentMethod}, classValue={ClassValue}, paid={AmountPaid}).",
            created.InvoiceNumber, attendance.Id, paymentMethod, totalClassValue, amountPaid);
    }

    // ── Issue #1 — Package Purchase Stripe Flow ──────────────────────────────
    // CreatePackagePurchaseIntentAsync + MarkInvoicePaidAsync close the loop on
    // *invoice*-anchored payments (vs. the attendance-anchored CreateIntentAsync
    // / MarkSucceededAsync pair above). The webhook dispatcher picks between
    // them via the `kind` metadata on the PaymentIntent.

    public async Task<PaymentIntentResult> CreatePackagePurchaseIntentAsync(string invoiceId)
    {
        var invoice = await _invoices.Find(i => i.Id == invoiceId).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("Invoice not found.");

        if (invoice.Status == "PAID")
            throw new InvalidOperationException("Invoice is already paid.");

        // For package purchases we deliberately bill the **full net** every time
        // — partial deposit isn't supported on the customer-facing buy flow
        // (per product spec: it's a digital item, full pay only).
        var amountDueNow = invoice.TotalNet;
        if (amountDueNow <= 0)
            throw new InvalidOperationException("Invoice has no outstanding amount.");

        var clientSecret = "";
        string paymentIntentId;
        var useEmbedded = false;
        var checkoutSessionId = "";

        var stripe = await GetStripeAsync();

        if (!stripe.Enabled || string.IsNullOrWhiteSpace(stripe.SecretKey))
        {
            // Dev / preview mode — mock secret so the front-end Stripe Elements
            // bootstrap completes and we can drive the confirm() callback for
            // local testing without a real Stripe account.
            paymentIntentId = $"pi_pkg_mock_{Guid.NewGuid():N}";
            clientSecret = $"{paymentIntentId}_secret_mock";

            _logger.LogInformation(
                "Stripe is disabled. Returning mock package-purchase intent {PaymentIntentId} for invoice {InvoiceNumber}.",
                paymentIntentId, invoice.InvoiceNumber);
        }
        else
        {
            EnsureStripeApiKey(stripe);
            var amountForStripe = IsZeroDecimalCurrency(Currency)
                ? (long)amountDueNow
                : (long)(amountDueNow * 100);

            var itemName = invoice.Notes?.Replace("Online package purchase — ", "").Trim();
            if (string.IsNullOrWhiteSpace(itemName)) itemName = "Soul Pilates package";

            var metadata = new System.Collections.Generic.Dictionary<string, string>
            {
                // `kind` is the discriminator the webhook switch reads.
                { "kind", "package_purchase" },
                { "invoiceId", invoice.Id! },
                { "invoiceNumber", invoice.InvoiceNumber },
                { "clientId", invoice.ClientId },
            };

            // Embedded Stripe Checkout — cleaner form; metadata rides the PaymentIntent
            // so the existing package_purchase webhook path finalises unchanged.
            var sessionService = new Stripe.Checkout.SessionService();
            var checkoutSession = await sessionService.CreateAsync(new Stripe.Checkout.SessionCreateOptions
            {
                UiMode = "embedded",
                Mode = "payment",
                RedirectOnCompletion = "never",
                LineItems = new System.Collections.Generic.List<Stripe.Checkout.SessionLineItemOptions>
                {
                    new()
                    {
                        Quantity = 1,
                        PriceData = new Stripe.Checkout.SessionLineItemPriceDataOptions
                        {
                            Currency = Currency.ToLowerInvariant(),
                            UnitAmount = amountForStripe,
                            ProductData = new Stripe.Checkout.SessionLineItemPriceDataProductDataOptions { Name = itemName },
                        },
                    },
                },
                PaymentIntentData = new Stripe.Checkout.SessionPaymentIntentDataOptions { Metadata = metadata },
                Metadata = metadata,
            });

            paymentIntentId = checkoutSession.PaymentIntentId;
            clientSecret = checkoutSession.ClientSecret;
            checkoutSessionId = checkoutSession.Id;
            useEmbedded = true;
        }

        // Audit trail — keeps PaymentService as the single source of truth.
        await _audit.LogAsync(
            action: "PACKAGE_PURCHASE_INTENT_CREATED",
            entityType: "Invoice",
            entityId: invoice.Id!,
            entityLabel: invoice.InvoiceNumber,
            metadata: new { paymentIntentId, amountDueNow, invoice.ClientId });

        // Surface the online-fee breakdown so the package payment page can itemise
        // base + VAT (online only), mirroring class checkout. OnlineFeeAmount was
        // folded into TotalNet when the invoice was created.
        var pkgFeeAmount = invoice.OnlineFeeAmount;
        var pkgBaseAmount = amountDueNow - pkgFeeAmount;
        var pkgFeePct = (await _settingsService.GetAsync()).OnlinePaymentFeePercentage;

        return new PaymentIntentResult
        {
            PaymentIntentId = paymentIntentId,
            ClientSecret = clientSecret,
            UseEmbeddedCheckout = useEmbedded,
            CheckoutSessionId = checkoutSessionId,
            Amount = amountDueNow,
            Currency = Currency,
            PublishableKey = stripe.PublishableKey,
            SessionFee = pkgBaseAmount, // base (pre-VAT); UI reads SessionFee for the itemised price
            FeeAmount = pkgFeeAmount,
            FeePercentage = pkgFeePct,
            AmountDueAtStudio = 0,
        };
    }

    public async Task<bool> MarkInvoicePaidAsync(string paymentIntentId)
    {
        // Pull the intent (real or mock) to recover the invoiceId from metadata.
        string? invoiceId = null;

        var stripeForInvoice = await GetStripeAsync();
        if (stripeForInvoice.Enabled && !string.IsNullOrWhiteSpace(stripeForInvoice.SecretKey)
            && !paymentIntentId.StartsWith("pi_pkg_mock_", StringComparison.Ordinal))
        {
            try
            {
                EnsureStripeApiKey(stripeForInvoice);
                var intentService = new PaymentIntentService();
                var intent = await intentService.GetAsync(paymentIntentId);
                if (intent.Metadata != null && intent.Metadata.TryGetValue("invoiceId", out var resolved))
                {
                    invoiceId = resolved;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not resolve PaymentIntent {PaymentIntentId} while marking invoice paid.", paymentIntentId);
                return false;
            }
        }

        if (string.IsNullOrWhiteSpace(invoiceId))
        {
            // Dev-mode mock intents don't go through Stripe so we can't recover the
            // invoice from intent.Metadata. Caller (the controller's confirm
            // endpoint) is responsible for invoking the parallel
            // MarkInvoicePaidForDevAsync helper with the invoiceId in hand.
            _logger.LogInformation("MarkInvoicePaidAsync skipped — no invoiceId resolved from {PaymentIntentId}.", paymentIntentId);
            return false;
        }

        return await MarkInvoicePaidByIdAsync(invoiceId, paymentIntentId);
    }

    /// <summary>
    /// Public helper shared by the webhook path and the dev-mode confirm
    /// endpoint. Idempotent — re-running for the same invoice is a no-op once
    /// it has flipped to PAID. Exposed on the interface so the API controller
    /// can finalise mock intents without a concrete-type cast.
    /// </summary>
    public async Task<bool> MarkInvoicePaidByIdAsync(string invoiceId, string paymentIntentId)
    {
        var invoice = await _invoices.Find(i => i.Id == invoiceId).FirstOrDefaultAsync();
        if (invoice == null)
        {
            _logger.LogWarning("MarkInvoicePaidByIdAsync: invoice {InvoiceId} not found.", invoiceId);
            return false;
        }
        if (invoice.Status == "PAID") return true; // idempotent re-entry guard

        var payment = new SoulPilates.Core.Entities.Payment
        {
            InvoiceId = invoiceId,
            PaymentDate = DateTime.UtcNow,
            AmountPaid = invoice.TotalNet,
            PaymentMethod = "STRIPE",
        };

        // InvoiceService.AddPaymentAsync handles: status transition, audit log,
        // email. We deliberately keep PaymentService as a thin orchestrator and
        // do NOT duplicate any of that logic here.
        await _invoiceService.AddPaymentAsync(invoiceId, payment);

        await _audit.LogAsync(
            action: "PACKAGE_PURCHASE_PAID",
            entityType: "Invoice",
            entityId: invoice.Id!,
            entityLabel: invoice.InvoiceNumber,
            metadata: new { paymentIntentId, invoice.TotalNet });

        return true;
    }
}
