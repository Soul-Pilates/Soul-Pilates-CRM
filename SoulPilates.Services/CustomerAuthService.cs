using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Driver;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Core.Notifications;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

public class CustomerAuthService : ICustomerAuthService
{
    private readonly IMongoCollection<CustomerAccount> _accounts;
    private readonly IMongoCollection<Client> _clients;
    private readonly IMongoCollection<Attendance> _attendances;
    private readonly IMongoCollection<ClientPackage> _packages;
    private readonly IMongoCollection<CalendarSession> _sessions;
    // SPM-110 — per-seat cancel reduces any linked booking invoice line
    // proportionally, so we read/write the Invoices collection directly here.
    private readonly MongoDbContext _paymentDb;
    private readonly IMongoCollection<Invoice> _invoices;
    private readonly IEmailService _emailService;
    // P1-S13: settings + wallet collaborators so the cancel flow obeys the
    // editable cancel-window and writes a ledger row mirroring admin cancels.
    private readonly ISettingsService _settingsService;
    private readonly IWalletService _walletService;
    // P4-S02 — Waitlist auto-promotion hook fired from CancelBookingAsync.
    private readonly IWaitlistService _waitlistService;
    // SPM-101 — Staff (Admin/Manager) push/email fan-out for self-service
    // cancel + reschedule events.
    private readonly INotificationPublisher _notifications;
    private readonly string _jwtSecret;

    public CustomerAuthService(
        MongoDbContext dbContext,
        IConfiguration config,
        IEmailService emailService,
        ISettingsService settingsService,
        IWalletService walletService,
        IWaitlistService waitlistService,
        INotificationPublisher notifications)
    {
        _accounts    = dbContext.GetCollection<CustomerAccount>("CustomerAccounts");
        _clients     = dbContext.GetCollection<Client>("Clients");
        _attendances = dbContext.GetCollection<Attendance>("Attendances");
        _packages    = dbContext.GetCollection<ClientPackage>("ClientPackages");
        _sessions    = dbContext.GetCollection<CalendarSession>("CalendarSessions");
        _paymentDb = dbContext;
        _invoices    = dbContext.GetCollection<Invoice>("Invoices");
        _emailService = emailService;
        _settingsService = settingsService;
        _walletService = walletService;
        _waitlistService = waitlistService;
        _notifications = notifications;
        _jwtSecret = config["JwtSettings:Secret"] ?? throw new Exception("Jwt secret not found");
    }

    // ── Email Verification Enabled Resolution ─────────────────────────────────
    /// <summary>
    /// Resolves whether email verification is currently enabled.
    /// Reads exclusively from <see cref="GlobalSettings.EnableSignUpEmailVerification"/>
    /// (admin-toggled at runtime in the dashboard). No appsettings fallback.
    /// </summary>
    private async Task<bool> IsEmailVerifyEnabledAsync()
    {
        var settings = await _settingsService.GetAsync();
        return settings.EnableSignUpEmailVerification == true;
    }

    // ── Register ──────────────────────────────────────────────────────────────
    public async Task<CustomerAccount> RegisterAsync(string fullName, string email, string password, string? phone, string? phoneCountryCode = null)
    {
        // SPM-94: normalize the email (trim + lower-case) before any lookup or
        // persistence so new accounts are stored consistently. This is what makes
        // the case-insensitive reset lookup reliable for accounts created from here
        // onward, and it tightens the duplicate check so "Foo@x.com" and
        // "foo@x.com" can't both register.
        email = (email ?? string.Empty).Trim().ToLowerInvariant();

        // Duplicate check. SPM-94: email is force-lowercased above, but EXISTING
        // accounts may store a mixed-case email, so an exact-match equality misses
        // them and a second account is created (after which case-insensitive login
        // resolves nondeterministically). Match case-insensitively using the same
        // anchored, escaped 'i' regex LoginAsync/RequestPasswordResetAsync use.
        var emailPattern = new MongoDB.Bson.BsonRegularExpression(
            $"^{System.Text.RegularExpressions.Regex.Escape(email)}$", "i");
        var exists = await _accounts
            .Find(Builders<CustomerAccount>.Filter.Regex(a => a.Email, emailPattern))
            .FirstOrDefaultAsync();
        if (exists != null) throw new Exception("An account with this email already exists.");

        // Duplicate phone check — an account is a single person's contact number, so
        // block a second account on the same phone. Compares by significant digits so
        // it catches both national ("901234567") and full ("+84901234567") storage
        // forms. Filler/placeholder numbers are skipped (see IsPlaceholderPhone).
        if (!string.IsNullOrWhiteSpace(phone) && !IsPlaceholderPhone(phone))
        {
            var target = SignificantPhoneDigits(phone);
            if (!string.IsNullOrEmpty(target))
            {
                var accountPhones = await _accounts
                    .Find(Builders<CustomerAccount>.Filter.And(
                        Builders<CustomerAccount>.Filter.Ne(a => a.PhoneNumber, null),
                        Builders<CustomerAccount>.Filter.Ne(a => a.PhoneNumber, "")))
                    .Project(a => a.PhoneNumber)
                    .ToListAsync();
                if (accountPhones.Any(p => SignificantPhoneDigits(p) == target))
                    throw new Exception("An account with this phone number already exists.");
            }
        }

        // Auto-link to existing Client record (phone first, then email).
        // P2-S13: phone may arrive in either pre-split form (e.g. "+84901234567",
        // typical for older clients), or in post-split form (e.g. national
        // "901234567" + phoneCountryCode "+84"). Match against both
        // representations.
        string? clientId = null;
        Client? linked = null;

        // Skip phone-matching for filler/placeholder numbers (e.g. 999999999,
        // 000000000, sequential): otherwise two unrelated people who both entered
        // a junk phone get linked to the SAME client and see each other's bookings.
        if (!string.IsNullOrWhiteSpace(phone) && !IsPlaceholderPhone(phone))
        {
            // Direct match against PhoneNumber (works for both forms).
            linked = await _clients.Find(c => c.PhoneNumber == phone).FirstOrDefaultAsync();

            // If we got the split form from the form, try matching the
            // (countryCode, national) pair against the entity's two fields.
            if (linked == null && !string.IsNullOrWhiteSpace(phoneCountryCode))
            {
                linked = await _clients
                    .Find(c => c.PhoneCountryCode == phoneCountryCode && c.PhoneNumber == phone)
                    .FirstOrDefaultAsync();
            }
        }

        if (linked == null)
            // SPM-94: email is force-lowercased above, but an EXISTING Client may
            // store a mixed-case email. An exact-match equality misses it and a
            // DUPLICATE Client gets created. Match case-insensitively with the same
            // anchored, escaped 'i' regex used for the account lookup above.
            linked = await _clients
                .Find(Builders<Client>.Filter.Regex(c => c.Email, emailPattern))
                .FirstOrDefaultAsync();

        if (linked != null)
        {
            clientId = linked.Id;
        }
        else
        {
            // Auto-create CRM Client record. Persist the split form when we
            // have it; otherwise fall back to dumping the raw value into
            // PhoneNumber (the migration command can split it later).
            var newClient = new Client
            {
                FullName = fullName,
                Email = email,
                PhoneNumber = phone,
                PhoneCountryCode = phoneCountryCode,
                ContactPlatform = "EMAIL"
            };
            await _clients.InsertOneAsync(newClient);
            clientId = newClient.Id;
        }

        var emailVerifyEnabled = await IsEmailVerifyEnabledAsync();
        var verificationToken = Guid.NewGuid().ToString("N");
        var account = new CustomerAccount
        {
            FullName = fullName,
            Email = email,
            PasswordHash = PasswordHasher.Hash(password),
            // CustomerAccount keeps a single phone field (not split) — it's
            // primarily the contact channel, not a CRM record. The CRM
            // Client carries the split form.
            PhoneNumber = phone,
            ClientId = clientId,
            // If email verify is disabled, auto-verify; otherwise send email
            EmailVerified = !emailVerifyEnabled,
            EmailVerificationToken = emailVerifyEnabled ? verificationToken : null,
            EmailVerificationExpiry = emailVerifyEnabled ? DateTime.UtcNow.AddHours(24) : null
        };

        await _accounts.InsertOneAsync(account);

        // Send verification email if enabled
        if (emailVerifyEnabled)
        {
            await _emailService.SendVerificationEmailAsync(email, fullName, verificationToken);
        }

        return account;
    }

    // ── Login ─────────────────────────────────────────────────────────────────
    public async Task<(string token, CustomerAccount account)?> LoginAsync(string email, string password)
    {
        // SPM-94: match the email case-insensitively (anchored, trimmed) for the
        // same reason as the reset lookup — registration now stores a normalized
        // (lower-cased) email, while older rows kept the as-typed casing. This
        // anchored regex matches BOTH, so it only ever broadens the set of inputs
        // that resolve to an existing account; any login that previously succeeded
        // via exact match still matches here. Password verification is unchanged.
        var loginPattern = new MongoDB.Bson.BsonRegularExpression(
            $"^{System.Text.RegularExpressions.Regex.Escape((email ?? string.Empty).Trim())}$", "i");
        var account = await _accounts
            .Find(Builders<CustomerAccount>.Filter.Regex(a => a.Email, loginPattern))
            .FirstOrDefaultAsync();
        if (account == null || !PasswordHasher.Verify(password, account.PasswordHash)) return null;

        // If verification is required and not yet verified, block login
        if (await IsEmailVerifyEnabledAsync() && !account.EmailVerified) return null;

        var token = GenerateJwt(account);
        return (token, account);
    }

    // ── Verify Email ──────────────────────────────────────────────────────────
    public async Task<bool> VerifyEmailAsync(string token)
    {
        var account = await _accounts.Find(a =>
            a.EmailVerificationToken == token &&
            a.EmailVerificationExpiry > DateTime.UtcNow
        ).FirstOrDefaultAsync();

        if (account == null) return false;

        var update = Builders<CustomerAccount>.Update
            .Set(a => a.EmailVerified, true)
            .Set(a => a.EmailVerificationToken, null)
            .Set(a => a.EmailVerificationExpiry, null);

        await _accounts.UpdateOneAsync(a => a.Id == account.Id, update);
        return true;
    }

    // ── Account Lookups ───────────────────────────────────────────────────────
    public async Task<CustomerAccount?> GetAccountByIdAsync(string accountId) =>
        await _accounts.Find(a => a.Id == accountId).FirstOrDefaultAsync();

    public async Task<CustomerAccount?> GetAccountByClientIdAsync(string clientId) =>
        await _accounts.Find(a => a.ClientId == clientId).FirstOrDefaultAsync();

    // ── My Bookings ───────────────────────────────────────────────────────────
    public async Task<IEnumerable<Attendance>> GetMyBookingsAsync(string clientId) =>
        await _attendances
            .Find(a => a.ClientId == clientId)
            .SortByDescending(a => a.BookedAt)
            .ToListAsync();

    /// <summary>
    /// Returns bookings joined with CalendarSession for rich UI rendering
    /// (date/time, instructor, format, class name).
    /// </summary>
    public async Task<IEnumerable<object>> GetMyBookingsEnrichedAsync(string clientId)
    {
        var bookings = await _attendances
            .Find(a => a.ClientId == clientId)
            .SortByDescending(a => a.BookedAt)
            .ToListAsync();

        if (bookings.Count == 0) return Array.Empty<object>();

        // Migrated historical attendances may not have a session attached;
        // we only project session details when one is present.
        var sessionIds = bookings
            .Where(b => !string.IsNullOrEmpty(b.CalendarSessionId))
            .Select(b => b.CalendarSessionId!)
            .Distinct()
            .ToList();
        var sessions = await _sessions.Find(s => sessionIds.Contains(s.Id!)).ToListAsync();
        var sessionMap = sessions.ToDictionary(s => s.Id!, s => s);

        return bookings.Select(b =>
        {
            CalendarSession? session = null;
            if (!string.IsNullOrEmpty(b.CalendarSessionId))
            {
                sessionMap.TryGetValue(b.CalendarSessionId, out session);
            }
            return new
            {
                id = b.Id,
                bookingReference = b.BookingReference,
                calendarSessionId = b.CalendarSessionId,
                // Which ClientPackage was charged — exposed so the My-Packages page
                // can attribute credit deductions to a specific package instance.
                packageInstanceId = b.PackageInstanceId,
                status = b.Status,
                bookingSource = b.BookingSource,
                bookedAt = b.BookedAt,
                isFreeClass = b.IsFreeClass,
                paymentMethod = b.PaymentMethod,
                amountPaid = b.AmountPaid,
                amountDueAtStudio = b.AmountDueAtStudio,
                // Multi-seat group bookings: surface so the My-Packages credit
                // history can render “-N credits” rather than the legacy “-1”.
                quantity = b.Quantity <= 0 ? 1 : b.Quantity,
                goals = b.Goals,
                // Session details
                className = session?.ClassName,
                instructorName = session?.InstructorName,
                instructorPhotoUrl = session?.InstructorPhotoUrl,
                format = session?.Format ?? "GROUP",
                level = session?.DifficultyLevel,
                focusArea = session?.FocusArea,
                imageUrl = session?.ImageUrl,
                equipmentType = session?.EquipmentType ?? b.EquipmentType,
                startTime = session?.StartTime,
                endTime = session?.EndTime,
                durationMinutes = session != null ? (int)(session.EndTime - session.StartTime).TotalMinutes : 60
            };
        });
    }

    /// <summary>
    /// Cancel a booking via the customer self-service flow.
    ///
    /// Cancellation policy (P1-S13):
    ///   1. Ownership: <paramref name="clientId"/> must match <see cref="Attendance.ClientId"/>.
    ///   2. Idempotent: re-cancelling an already-cancelled attendance is a 200 no-op rather
    ///      than throwing. The UX is otherwise jarring on flaky networks where the customer
    ///      double-taps Confirm.
    ///   3. Cancel window: read from <see cref="GlobalSettings.CancelWindowHoursGroup"/> /
    ///      <see cref="GlobalSettings.CancelWindowHoursPrivate"/>. Below the threshold the
    ///      cancellation is recorded as <c>LATE_CANCEL</c>; the credit is NOT refunded.
    ///   4. Stripe-paid bookings (deposit or full): always treated as LATE_CANCEL with a
    ///      "deposit retained per studio policy" message. Refund logic is deferred to a
    ///      future Stripe-aware slice.
    ///   5. CalendarSession.CurrentBookings is decremented (filtered on &gt; 0 to prevent
    ///      a negative count if the row drifted).
    ///   6. Refunds delegate to <see cref="IWalletService.RefundCreditAsync"/> so a
    ///      <c>PackageLedgerLog</c> entry is written exactly like admin-initiated cancels.
    ///
    /// SPM-110: when <paramref name="seatsToCancel"/> is supplied and is less than the
    /// booking's current <see cref="Attendance.Quantity"/>, only that many seats are
    /// released. The SAME cancel-window policy is applied PER seat — in-window cancels
    /// refund exactly <paramref name="seatsToCancel"/> package credits and shrink any
    /// linked invoice line proportionally; late cancels forfeit those seats. The
    /// attendance stays BOOKED with the remaining seats. A null/≥Quantity value keeps the
    /// original full-cancel behaviour for backward compatibility.
    /// </summary>
    public async Task<object> CancelBookingAsync(string clientId, string attendanceId, int? seatsToCancel = null)
    {
        await using var gate = await PaymentLock.TakeAsync(_paymentDb, "booking:" + attendanceId);
        var attendance = await _attendances.Find(a => a.Id == attendanceId).FirstOrDefaultAsync()
            ?? throw new Exception("Booking not found.");

        // 1) Ownership guard. We compare against the JWT's `clientId` claim - which is the
        //    Client.Id this CustomerAccount is linked to - rather than the account id
        //    directly. This means a brand-new customer who hasn't been auto-linked yet
        //    can't cancel anyone's booking (their claim will be empty).
        if (string.IsNullOrEmpty(clientId) || attendance.ClientId != clientId)
            throw new UnauthorizedAccessException("You can only cancel your own bookings.");

        await PaymentLock.EnsureMovableAsync(_paymentDb, attendanceId);
        // 2) Idempotency. If it's already cancelled (any flavour), short-circuit with the
        //    existing status so the UI's success path runs and the toast doesn't lie.
        if (attendance.Status is "CANCELLED" or "LATE_CANCEL" or "RESCHEDULED")
        {
            return new
            {
                success = true,
                idempotent = true,
                isLateCancel = attendance.Status == "LATE_CANCEL",
                status = attendance.Status,
                creditRefunded = false,
                rescheduleEligible = false,
                message = attendance.Status == "RESCHEDULED"
                    ? "This booking was already rescheduled."
                    : "This booking was already cancelled."
            };
        }

        if (string.IsNullOrEmpty(attendance.CalendarSessionId))
            throw new Exception("This booking is a migrated historical record and cannot be cancelled online.");

        var session = await _sessions.Find(s => s.Id == attendance.CalendarSessionId).FirstOrDefaultAsync()
            ?? throw new Exception("Session not found.");

        // 3) Resolve the cancel window based on the payment method tier + session format.
        var settings = await _settingsService.GetAsync();
        var requiredHours = ResolveCancelWindow(settings, attendance.PaymentMethod, session.Format);

        var hoursUntilStart = (session.StartTime - DateTime.UtcNow).TotalHours;
        var withinWindow = hoursUntilStart >= requiredHours;

        var isLateCancel = !withinWindow;
        var newStatus = isLateCancel ? "LATE_CANCEL" : "CANCELLED";

        // ── SPM-110 — Partial (per-seat) cancel ───────────────────────────────
        // Release only SOME seats of a multi-seat group booking. We treat the
        // request as partial only when a positive seatsToCancel is supplied that
        // is strictly LESS than the booking's current seat count; null / ≤0 /
        // ≥Quantity all fall through to the legacy full-cancel below (backward
        // compatible). The booking stays BOOKED with the remaining seats and the
        // SAME window policy is applied per seat (refund in-window, forfeit late).
        var currentQuantity = attendance.Quantity <= 0 ? 1 : attendance.Quantity;
        if (seatsToCancel.HasValue && seatsToCancel.Value > 0 && seatsToCancel.Value < currentQuantity)
        {
            var seats = seatsToCancel.Value;
            var remainingSeats = currentQuantity - seats;

            // 1) Decrement the seat count on the attendance; it remains BOOKED.
            //    Filtered on the current Quantity so two concurrent partial cancels
            //    can't both subtract from a stale value and over-release seats.
            var qtyUpdate = await _attendances.UpdateOneAsync(
                Builders<Attendance>.Filter.And(
                    Builders<Attendance>.Filter.Eq(a => a.Id, attendanceId),
                    Builders<Attendance>.Filter.Eq(a => a.Quantity, currentQuantity)),
                Builders<Attendance>.Update.Set(a => a.Quantity, remainingSeats));

            if (qtyUpdate.ModifiedCount == 0)
                throw new Exception("This booking was modified concurrently. Please refresh and try again.");

            // 2) Refund exactly `seats` package credits when in-window. Mirrors the
            //    full-cancel refund (ledger-driven, idempotent, multi-wallet aware)
            //    but caps the returned credits at the cancelled seat count so the
            //    seats the customer is keeping stay deducted.
            var seatsCreditRefunded = false;
            var refundedSeatCount = 0;
            if (!isLateCancel)
            {
                var (refundedCount, hasTrail) =
                    await _walletService.RefundPartialCreditByAttendanceWithTrailAsync(attendance.Id!, seats);
                refundedSeatCount = refundedCount;
                seatsCreditRefunded = refundedCount > 0;
                if (!hasTrail && !string.IsNullOrWhiteSpace(attendance.PackageInstanceId)
                    && string.Equals(attendance.PaymentMethod, "PACKAGE_CREDIT", StringComparison.OrdinalIgnoreCase))
                {
                    // Legacy fallback (no ledger trail): return `seats` credits to
                    // the recorded wallet. Same SPM-108 gate as the full path, plus
                    // a PaymentMethod check — PackageInstanceId alone can be a
                    // pre-confirmation UI hint on a never-paid RESERVED booking.
                    var ok = await _walletService.RefundCreditAsync(
                        attendance.PackageInstanceId,
                        attendance.RescheduledFromAttendanceId ?? attendance.Id!, seats);
                    if (ok) { seatsCreditRefunded = true; refundedSeatCount = seats; }
                }
            }
            else
            {
                // Late forfeit: the credits for these seats are NOT returned. Neutralise
                // their ledger net (ledger-only FORFEIT rows, no wallet change) so a LATER
                // in-window cancel of the booking's remaining seats can't over-refund the
                // seats forfeited here. Safe no-op for non-credit bookings (no net trail).
                await _walletService.ForfeitCreditByAttendanceAsync(attendance.Id!, seats);
            }

            // 3) Reduce any linked invoice line proportionally (quantity + amounts).
            await ReduceLinkedInvoiceForSeatsAsync(attendanceId, seats);

            // 4) Free up exactly `seats` slots on the session (never below zero).
            var partialDecFilter = Builders<CalendarSession>.Filter.And(
                Builders<CalendarSession>.Filter.Eq(s => s.Id, session.Id),
                Builders<CalendarSession>.Filter.Gte(s => s.CurrentBookings, seats));
            var decResult = await _sessions.UpdateOneAsync(partialDecFilter,
                Builders<CalendarSession>.Update.Inc(s => s.CurrentBookings, -seats));
            if (decResult.ModifiedCount == 0)
            {
                // Row drifted below `seats`; clamp whatever is left down to zero
                // rather than leaving a phantom-occupied seat.
                await _sessions.UpdateOneAsync(
                    Builders<CalendarSession>.Filter.And(
                        Builders<CalendarSession>.Filter.Eq(s => s.Id, session.Id),
                        Builders<CalendarSession>.Filter.Gt(s => s.CurrentBookings, 0)),
                    Builders<CalendarSession>.Update.Set(s => s.CurrentBookings, 0));
            }

            // 5) Promote the waitlist — seats just opened up. Fire-and-log.
            try
            {
                await _waitlistService.TryPromoteNextAsync(session.Id!);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(
                    $"[CustomerAuthService] Waitlist promotion failed for session {session.Id} after client {clientId} released {seats} seat(s); partial cancel itself succeeded. {ex.Message}");
            }

            // 6) Notify staff/customer — same fan-out the full cancel uses.
            NotifyBookingCancelled(attendance, session);

            var partialMessage = isLateCancel
                ? $"Released {seats} seat(s). As this is within {requiredHours}h of class start, those seats count as a late cancellation. {remainingSeats} seat(s) remain booked."
                : seatsCreditRefunded
                    ? $"Released {seats} seat(s) and restored {refundedSeatCount} credit(s). {remainingSeats} seat(s) remain booked."
                    : $"Released {seats} seat(s). {remainingSeats} seat(s) remain booked.";

            return new
            {
                success = true,
                idempotent = false,
                partial = true,
                isLateCancel,
                status = "BOOKED",
                seatsCancelled = seats,
                remainingSeats,
                creditRefunded = seatsCreditRefunded,
                creditsRefunded = refundedSeatCount,
                rescheduleEligible = false,
                requiredHours,
                message = partialMessage
            };
        }

        // 4) Check reschedule eligibility so the frontend can offer the option.
        var rescheduleEligible = false;
        if (isLateCancel && settings.EnableLateReschedule
            && settings.LateRescheduleEligibleMethods.Contains((attendance.PaymentMethod ?? "").Replace("SEPAY_", "STRIPE_").Replace("PAYOS_", "STRIPE_")))
        {
            var (eligible, _, _) = await GetRescheduleEligibilityAsync(clientId);
            rescheduleEligible = eligible;
        }

        await _attendances.UpdateOneAsync(a => a.Id == attendanceId,
            Builders<Attendance>.Update.Set(a => a.Status, newStatus));

        // 5) Refund credit only when in-window (not a late cancel).
        //    The ledger-driven helper handles multi-wallet PACKAGE_CREDIT bookings
        //    where the original deduction spanned more than one ClientPackage —
        //    falling back to the single-wallet path would silently leak credits
        //    when the FIFO chain crossed a wallet boundary.
        //
        //    SPM-108: the blind RefundCreditAsync(PackageInstanceId) fallback adds
        //    +1 to a wallet WITHOUT consulting the ledger, so it must only run for
        //    genuinely legacy rows that have NO ledger trail at all (e.g. imports
        //    from the old Google-Sheet source). If a ledger trail exists — even one
        //    whose net is already 0 because the credit was refunded by an earlier
        //    cancel surface — running the fallback would phantom-refund a credit
        //    (the owner-reported 1 -> 2). hasLedgerTrail gates that out.
        var creditRefunded = false;
        if (!isLateCancel)
        {
            var (refunded, hasLedgerTrail) =
                await _walletService.RefundCreditByAttendanceWithTrailAsync(attendance.Id!);
            creditRefunded = refunded;
            if (!hasLedgerTrail && !string.IsNullOrWhiteSpace(attendance.PackageInstanceId)
                && string.Equals(attendance.PaymentMethod, "PACKAGE_CREDIT", StringComparison.OrdinalIgnoreCase))
            {
                // Legacy fallback for migrated rows that have no ledger trail.
                // SPM-108: attach the refund to the attendance the credit was actually
                // DEDUCTED under. For a rescheduled booking the deduction lives on the
                // ORIGINAL attendance (the credit was carried, not re-deducted), so
                // refunding under this row's id would leave the original net-negative and
                // re-refundable later. RescheduledFromAttendanceId ?? Id targets the deduction.
                //
                // The PaymentMethod check is a second, necessary gate: PackageInstanceId
                // can be set on a RESERVED-but-never-confirmed booking purely as a UI
                // hint (BookingController.ReserveSpot's auto-match), with no deduction
                // — ledger or legacy — ever having happened. Without this, cancelling
                // an unpaid reservation phantom-refunds a credit that was never spent.
                creditRefunded = await _walletService.RefundCreditAsync(
                    attendance.PackageInstanceId, attendance.RescheduledFromAttendanceId ?? attendance.Id!);
            }
        }

        // 6) Free up the session slot. Filtered on CurrentBookings > 0 so we never
        //    write a negative count if the row was already decremented elsewhere.
        var decFilter = Builders<CalendarSession>.Filter.And(
            Builders<CalendarSession>.Filter.Eq(s => s.Id, session.Id),
            Builders<CalendarSession>.Filter.Gt(s => s.CurrentBookings, 0));
        await _sessions.UpdateOneAsync(decFilter,
            Builders<CalendarSession>.Update.Inc(s => s.CurrentBookings, -1));

        // P4-S02 — Promote the next waitlist entry (if any). Fire-and-log:
        // the cancellation is the user's primary intent, so any failure to
        // promote logs a warning and returns the cancel-success regardless.
        try
        {
            await _waitlistService.TryPromoteNextAsync(session.Id!);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(
                $"[CustomerAuthService] Waitlist promotion failed for session {session.Id} after client {clientId} cancelled; cancel itself succeeded. {ex.Message}");
        }

        // SPM-101 — Notify the affected customer (email) + studio Admin/Manager
        // staff (push w/ email fallback). Fire-and-forget so a notification
        // hiccup never fails the cancellation the customer just confirmed.
        NotifyBookingCancelled(attendance, session);

        // Compose the customer-facing message — branches by payment tier.
        string message;
        var isStripePaid = attendance.PaymentMethod is "STRIPE_DEPOSIT" or "STRIPE_FULL" or "PAYOS_DEPOSIT" or "PAYOS_FULL" or "SEPAY_DEPOSIT" or "SEPAY_FULL";
        if (isLateCancel && rescheduleEligible)
            message = $"This is within {requiredHours}h of class start — you can still reschedule instead of losing your booking.";
        else if (isStripePaid && isLateCancel)
            message = "Cancelled. Your payment was retained per studio policy. Contact the studio for refund queries.";
        else if (isLateCancel)
            message = $"Cancelled. As this is within {requiredHours}h of class start, this counts as a late cancellation.";
        else if (isStripePaid)
            message = "Cancelled. Contact the studio to confirm your refund.";
        else
            message = "Cancelled successfully. Your credit has been restored.";

        return new
        {
            success = true,
            idempotent = false,
            isLateCancel,
            status = newStatus,
            creditRefunded,
            stripeDeferred = isStripePaid,
            rescheduleEligible,
            requiredHours,
            message
        };
    }

    // ── SPM-110 — Proportional invoice reduction for a per-seat cancel ─────────
    /// <summary>
    /// Reduces any invoice line linked to <paramref name="attendanceId"/> by
    /// <paramref name="seatsToRemove"/> seats, keeping the per-unit price intact and
    /// recomputing <see cref="InvoiceLine.LineTotal"/>, the per-line discount, and the
    /// invoice header totals proportionally. Mirrors the linked-line lookup the
    /// Scheduling/Payment services use (<c>InvoiceLine.AttendanceId == attendanceId</c>).
    /// <para>
    /// No-op when there is no linked line, the line isn't a multi-quantity class line,
    /// or removing the seats would zero/over-empty the line — partial cancels never
    /// fully void a line here (that's the full-cancel surface's concern). The
    /// reduction is proportional and idempotent at the seat granularity because the
    /// attendance's own Quantity is the source of truth for how many seats remain.
    /// </para>
    /// </summary>
    private async Task ReduceLinkedInvoiceForSeatsAsync(string attendanceId, int seatsToRemove)
    {
        if (seatsToRemove <= 0) return;

        var linkedInvoices = await _invoices.Find(
            Builders<Invoice>.Filter.ElemMatch(i => i.Lines, l => l.AttendanceId == attendanceId)
        ).ToListAsync();

        foreach (var inv in linkedInvoices)
        {
            var changed = false;
            foreach (var line in inv.Lines)
            {
                if (line.AttendanceId != attendanceId) continue;
                // Only reduce when there are strictly more seats than we're removing —
                // never drive a line to zero/negative on a partial cancel.
                if (line.Quantity <= seatsToRemove) continue;

                // Per-unit discount preserved so the proportional split stays exact.
                var perUnitDiscount = line.Quantity > 0 ? line.LineDiscount / line.Quantity : 0m;

                line.Quantity -= seatsToRemove;
                line.LineDiscount = perUnitDiscount * line.Quantity;
                line.LineTotal = (line.UnitPrice * line.Quantity) - line.LineDiscount;
                changed = true;
            }

            if (!changed) continue;

            // Recompute the invoice header totals from the (now-reduced) lines so the
            // receipt/AR view reflects the released seats.
            inv.TotalGross = inv.Lines.Sum(l => l.UnitPrice * l.Quantity);
            inv.TotalDiscount = inv.Lines.Sum(l => l.LineDiscount);
            inv.TotalNet = inv.TotalGross - inv.TotalDiscount + inv.TotalTax + inv.OnlineFeeAmount;
            if (inv.PaymentMethod is "SEPAY" or "PAYOS" or "STRIPE")
            {
                var paid = (await _paymentDb.GetCollection<Payment>("Payments").Find(p => p.InvoiceId == inv.Id).ToListAsync())
                    .Sum(p => p.AmountPaid);
                inv.Status = paid >= inv.TotalNet ? "PAID" : "PARTIAL";
                await _attendances.UpdateOneAsync(a => a.Id == attendanceId,
                    Builders<Attendance>.Update.Set(a => a.AmountDueAtStudio, Math.Max(0, inv.TotalNet - paid)));
            }
            await _invoices.ReplaceOneAsync(i => i.Id == inv.Id, inv);
        }
    }

    // ── Per-Payment-Method Cancel Window Resolution ───────────────────────────
    /// <summary>
    /// Returns the cancel-window hours for the given payment method + session
    /// format combination. Used by both cancel and reschedule flows.
    /// </summary>
    private static int ResolveCancelWindow(GlobalSettings s, string? paymentMethod, string format)
    {
        var isPrivate = format == "PRIVATE";
        return paymentMethod switch
        {
            "PACKAGE_CREDIT" => isPrivate ? s.CancelWindowHoursCreditPrivate : s.CancelWindowHoursCreditGroup,
            "STRIPE_DEPOSIT" or "STRIPE_FULL" or "PAYOS_DEPOSIT" or "PAYOS_FULL" or "SEPAY_DEPOSIT" or "SEPAY_FULL" => isPrivate ? s.CancelWindowHoursOnlinePrivate : s.CancelWindowHoursOnlineGroup,
            "PAY_AT_STUDIO" => isPrivate ? s.CancelWindowHoursStudioPrivate : s.CancelWindowHoursStudioGroup,
            // Fallback: use studio tier (most generous default for unknown methods).
            _ => isPrivate ? s.CancelWindowHoursStudioPrivate : s.CancelWindowHoursStudioGroup,
        };
    }

    // ── Late Reschedule ──────────────────────────────────────────────────────────

    /// <summary>
    /// Reschedule a booking to a different session within the late-cancel window.
    /// The original credit/payment carries over — no new deduction, no refund.
    /// </summary>
    public async Task<object> RescheduleBookingAsync(string clientId, string attendanceId, string newSessionId)
    {
        await using var gate = await PaymentLock.TakeAsync(_paymentDb, "booking:" + attendanceId);
        var attendance = await _attendances.Find(a => a.Id == attendanceId).FirstOrDefaultAsync()
            ?? throw new Exception("Booking not found.");

        // Ownership guard
        if (string.IsNullOrEmpty(clientId) || attendance.ClientId != clientId)
            throw new UnauthorizedAccessException("You can only reschedule your own bookings.");

        await PaymentLock.EnsureMovableAsync(_paymentDb, attendanceId);
        // Must be BOOKED (not already cancelled/rescheduled/checked-in)
        if (attendance.Status != "BOOKED")
            throw new Exception($"Cannot reschedule a booking with status '{attendance.Status}'.");

        if (attendance.HasBeenRescheduled)
            throw new Exception("This booking has already been rescheduled.");

        if (string.IsNullOrEmpty(attendance.CalendarSessionId))
            throw new Exception("This booking is a migrated historical record and cannot be rescheduled.");

        var originalSession = await _sessions.Find(s => s.Id == attendance.CalendarSessionId).FirstOrDefaultAsync()
            ?? throw new Exception("Original session not found.");

        var newSession = await _sessions.Find(s => s.Id == newSessionId).FirstOrDefaultAsync()
            ?? throw new Exception("Target session not found.");

        // Format must match (can't reschedule a GROUP into a PRIVATE or vice versa)
        if (originalSession.Format != newSession.Format)
            throw new Exception($"Cannot reschedule from {originalSession.Format} to {newSession.Format}. Formats must match.");

        // Target session must have capacity
        if (newSession.CurrentBookings >= newSession.Capacity)
            throw new Exception("The target session is full. Please choose another class.");

        // Target session must be in the future
        if (newSession.StartTime <= DateTime.UtcNow)
            throw new Exception("Cannot reschedule to a session that has already started.");

        // Verify this is a late cancel scenario (within the cancel window)
        var settings = await _settingsService.GetAsync();

        // Verify reschedule is enabled and this payment method is eligible
        if (!settings.EnableLateReschedule)
            throw new Exception("Late reschedule is not currently enabled.");

        if (!settings.LateRescheduleEligibleMethods.Contains((attendance.PaymentMethod ?? "").Replace("SEPAY_", "STRIPE_").Replace("PAYOS_", "STRIPE_")))
            throw new Exception("Your payment method is not eligible for late reschedule.");

        // Check eligibility
        var (eligible, remaining, max) = await GetRescheduleEligibilityAsync(clientId);
        if (!eligible)
            throw new Exception(settings.LateRescheduleMode == "ACCOUNT"
                ? $"You've used all {max} reschedule(s) this month."
                : "This booking has already been rescheduled.");

        // ── Execute the reschedule ──

        var seats = Math.Max(1, attendance.Quantity);
        var claimed = await _sessions.UpdateOneAsync(s => s.Id == newSessionId && s.Status == "SCHEDULED" &&
            s.CurrentBookings <= s.Capacity - seats, Builders<CalendarSession>.Update.Inc(s => s.CurrentBookings, seats));
        if (claimed.ModifiedCount != 1) throw new InvalidOperationException("Session no longer available.");

        // 1. Mark original attendance as RESCHEDULED
        await _attendances.UpdateOneAsync(a => a.Id == attendanceId,
            Builders<Attendance>.Update
                .Set(a => a.Status, "RESCHEDULED")
                .Set(a => a.HasBeenRescheduled, true));

        // 2. Decrement original session's CurrentBookings
        var decFilter = Builders<CalendarSession>.Filter.And(
            Builders<CalendarSession>.Filter.Eq(s => s.Id, originalSession.Id),
            Builders<CalendarSession>.Filter.Gte(s => s.CurrentBookings, seats));
        await _sessions.UpdateOneAsync(decFilter,
            Builders<CalendarSession>.Update.Inc(s => s.CurrentBookings, -seats));

        // 3. Create new attendance on the target session (carries over the original credit)
        var newAttendance = new Attendance
        {
            CalendarSessionId = newSessionId,
            ClientId = clientId,
            PackageInstanceId = attendance.PackageInstanceId,
            Status = "BOOKED",
            IsFreeClass = attendance.IsFreeClass,
            CountsTowardsCommission = attendance.CountsTowardsCommission,
            BookedAt = DateTime.UtcNow,
            BookingReference = GenerateBookingReference(),
            ClientName = attendance.ClientName,
            ClientPhone = attendance.ClientPhone,
            ClientEmail = attendance.ClientEmail,
            BookingSource = "ONLINE",
            Goals = attendance.Goals,
            EquipmentType = attendance.EquipmentType,
            PaymentMethod = attendance.PaymentMethod,
            StripePaymentIntentId = attendance.StripePaymentIntentId,
            AmountPaid = attendance.AmountPaid,
            AmountDueAtStudio = attendance.AmountDueAtStudio,
            Quantity = attendance.Quantity,
            RescheduledFromAttendanceId = attendance.Id,
        };
        await _attendances.InsertOneAsync(newAttendance);
        await _invoices.UpdateManyAsync(i => i.Lines.Any(l => l.AttendanceId == attendanceId),
            Builders<Invoice>.Update.Set("Lines.$.AttendanceId", MongoDB.Bson.ObjectId.Parse(newAttendance.Id))
                .Set("Lines.$.CalendarSessionId", MongoDB.Bson.ObjectId.Parse(newSessionId)));

        // 5. Record the usage on the CustomerAccount
        var account = await _accounts.Find(a => a.ClientId == clientId).FirstOrDefaultAsync();
        if (account != null)
        {
            var accountUpdate = Builders<CustomerAccount>.Update
                .Push(a => a.LateRescheduleUsedDates, DateTime.UtcNow)
                .Push(a => a.RescheduledAttendanceIds, attendanceId)
                .Set(a => a.UpdatedAt, DateTime.UtcNow);
            await _accounts.UpdateOneAsync(a => a.Id == account.Id, accountUpdate);
        }

        // 6. Promote waitlist on original session (slot freed up)
        try { await _waitlistService.TryPromoteNextAsync(originalSession.Id!); }
        catch (Exception ex)
        {
            Console.Error.WriteLine(
                $"[CustomerAuthService] Waitlist promotion after reschedule failed for session {originalSession.Id}: {ex.Message}");
        }

        // 7. Send email confirmation for the rescheduled booking
        if (!string.IsNullOrWhiteSpace(attendance.ClientEmail))
        {
            _ = _emailService.SendBookingConfirmationAsync(
                attendance.ClientEmail, attendance.ClientName ?? "Customer",
                newAttendance.BookingReference, newSession.ClassName,
                newSession.InstructorName, newSession.StartTime, newSession.Format,
                newSession.EndTime);
        }

        // SPM-101 — Notify studio Admin/Manager staff that a customer moved a
        // booking. (The customer is already informed via the confirmation email
        // above.) Fire-and-forget — never fails the reschedule.
        NotifyBookingRescheduled(attendance, originalSession, newSession);

        return new
        {
            success = true,
            newAttendanceId = newAttendance.Id,
            newBookingReference = newAttendance.BookingReference,
            newClassName = newSession.ClassName,
            newStartTime = newSession.StartTime,
            newInstructorName = newSession.InstructorName,
            message = $"Rescheduled! Your booking has been moved to {newSession.ClassName} on {StudioTime.Local(newSession.StartTime):ddd dd MMM, hh:mm tt}."
        };
    }

    // ── SPM-101 — Cancel/Reschedule Notifications ─────────────────────────────

    /// <summary>
    /// SPM-101 — fire-and-forget fan-out for a customer self-service cancel:
    ///   (i) the affected customer via email (push isn't available for the
    ///       customer-facing surface, so we email — same channel the
    ///       confirmation path uses), and
    ///   (ii) studio Admin/Manager staff via the notification publisher
    ///        (push with email fallback, gated by the per-role matrix).
    /// Notifications must never fail the cancellation, so each leg is wrapped
    /// and swallowed.
    /// </summary>
    private void NotifyBookingCancelled(Attendance attendance, CalendarSession session)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(attendance.ClientEmail))
                {
                    await _emailService.SendClassCancelledAsync(
                        attendance.ClientEmail,
                        attendance.ClientName ?? "Customer",
                        session.ClassName,
                        session.StartTime);
                }
            }
            catch { /* email service already no-ops when SMTP is disabled */ }

            try
            {
                var who = string.IsNullOrWhiteSpace(attendance.ClientName)
                    ? "A client"
                    : attendance.ClientName;
                var payload = new PushPayload
                {
                    Title = "Booking cancelled",
                    Body  = $"{who} cancelled {session.ClassName} · {StudioTime.Local(session.StartTime):ddd HH:mm}",
                    Icon  = "/icons/icon-192.png",
                    Badge = "/icons/icon-192.png",
                    Url   = $"/admin/calendar?session={session.Id}",
                    Tag   = $"booking-cancelled-{attendance.Id}",
                };
                await _notifications.PublishToRolesAsync(
                    new[] { "Admin", "Manager", "Owner" },
                    NotificationCategory.BookingCancelled,
                    payload);
            }
            catch { /* publisher already logs */ }
        });
    }

    /// <summary>
    /// SPM-101 — fire-and-forget Admin/Manager fan-out for a customer
    /// self-service reschedule. The customer is informed via the booking
    /// confirmation email sent inline by <see cref="RescheduleBookingAsync"/>,
    /// so this only covers the staff leg. Never fails the reschedule.
    /// </summary>
    private void NotifyBookingRescheduled(Attendance attendance, CalendarSession originalSession, CalendarSession newSession)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var who = string.IsNullOrWhiteSpace(attendance.ClientName)
                    ? "A client"
                    : attendance.ClientName;
                var payload = new PushPayload
                {
                    Title = "Booking rescheduled",
                    Body  = $"{who} moved {originalSession.ClassName} · {StudioTime.Local(originalSession.StartTime):ddd HH:mm} to {newSession.ClassName} · {StudioTime.Local(newSession.StartTime):ddd HH:mm}",
                    Icon  = "/icons/icon-192.png",
                    Badge = "/icons/icon-192.png",
                    Url   = $"/admin/calendar?session={newSession.Id}",
                    Tag   = $"booking-rescheduled-{attendance.Id}",
                };
                await _notifications.PublishToRolesAsync(
                    new[] { "Admin", "Manager", "Owner" },
                    NotificationCategory.BookingRescheduled,
                    payload);
            }
            catch { /* publisher already logs */ }
        });
    }

    /// <summary>
    /// Check if the customer is eligible for a late reschedule based on
    /// the current settings mode (ACCOUNT monthly cap vs BOOKING one-time).
    /// </summary>
    public async Task<(bool eligible, int remaining, int max)> GetRescheduleEligibilityAsync(string clientId)
    {
        var settings = await _settingsService.GetAsync();
        if (!settings.EnableLateReschedule)
            return (false, 0, 0);

        var account = await _accounts.Find(a => a.ClientId == clientId).FirstOrDefaultAsync();
        if (account == null)
            return (false, 0, settings.LateRescheduleMaxPerMonth);

        var max = settings.LateRescheduleMaxPerMonth;

        if (settings.LateRescheduleMode == "BOOKING")
        {
            // BOOKING mode: no monthly cap — each booking gets one chance.
            // Eligibility is determined per-booking in the reschedule method itself.
            // Here we return a general "yes, the feature is active" signal.
            return (true, max, max);
        }

        // ACCOUNT mode: count usages in the current UTC month
        var now = DateTime.UtcNow;
        var usedThisMonth = account.LateRescheduleUsedDates
            .Count(d => d.Year == now.Year && d.Month == now.Month);
        var remaining = Math.Max(0, max - usedThisMonth);
        return (remaining > 0, remaining, max);
    }

    /// <summary>
    /// Admin action: reset the customer's late-reschedule grace so they can
    /// use it again. Clears both the monthly usage dates and the per-booking list.
    /// </summary>
    public async Task<bool> ResetRescheduleGraceAsync(string clientId)
    {
        var account = await _accounts.Find(a => a.ClientId == clientId).FirstOrDefaultAsync();
        if (account == null) return false;

        var update = Builders<CustomerAccount>.Update
            .Set(a => a.LateRescheduleUsedDates, new List<DateTime>())
            .Set(a => a.RescheduledAttendanceIds, new List<string>())
            .Set(a => a.UpdatedAt, DateTime.UtcNow);
        var result = await _accounts.UpdateOneAsync(a => a.Id == account.Id, update);
        return result.ModifiedCount > 0;
    }

    /// <summary>Generate a unique booking reference (e.g. SP-260518-7321).</summary>
    private static string GenerateBookingReference()
    {
        var now = DateTime.UtcNow;
        var rand = new Random().Next(1000, 9999);
        return $"SP-{now:yyMMdd}-{rand}";
    }

    // ── My Packages ───────────────────────────────────────────────────────────
    public async Task<IEnumerable<ClientPackage>> GetMyPackagesAsync(string clientId) =>
        await _packages
            .Find(p => p.ClientId == clientId)
            .SortByDescending(p => p.ActivationDate)
            .ToListAsync();

    // ── Update Profile ────────────────────────────────────────────────────────
    public async Task<bool> UpdateProfileAsync(string accountId, string fullName, string? phone, string? country)
    {
        var update = Builders<CustomerAccount>.Update
            .Set(a => a.FullName, fullName)
            .Set(a => a.PhoneNumber, phone)
            .Set(a => a.CountryOfOrigin, country)
            .Set(a => a.UpdatedAt, DateTime.UtcNow);

        var result = await _accounts.UpdateOneAsync(a => a.Id == accountId, update);

        // Mirror name/phone update to linked Client if exists
        var account = await _accounts.Find(a => a.Id == accountId).FirstOrDefaultAsync();
        if (account?.ClientId != null)
        {
            var clientUpdate = Builders<Client>.Update
                .Set(c => c.FullName, fullName)
                .Set(c => c.PhoneNumber, phone)
                .Set(c => c.CountryOfOrigin, country)
                .Set(c => c.UpdatedAt, DateTime.UtcNow);
            await _clients.UpdateOneAsync(c => c.Id == account.ClientId, clientUpdate);
        }

        return result.ModifiedCount > 0;
    }

    // ── Complete Onboarding ───────────────────────────────────────────────────
    public async Task<bool> CompleteOnboardingAsync(string accountId, DateTime? dateOfBirth, string? medicalHistory, string? referralSource)
    {
        var update = Builders<CustomerAccount>.Update
            .Set(a => a.DateOfBirth, dateOfBirth)
            .Set(a => a.MedicalHistory, medicalHistory)
            .Set(a => a.ReferralSource, referralSource)
            .Set(a => a.OnboardingCompleted, true)
            .Set(a => a.UpdatedAt, DateTime.UtcNow);

        var result = await _accounts.UpdateOneAsync(a => a.Id == accountId, update);

        // Mirror onboarding answers to the linked CRM Client so the admin
        // profile (which reads the Client, not the CustomerAccount) shows the
        // medical notes and self-reported referral source. DOB was already
        // mirrored; medical + referral were previously dropped here — the root
        // cause of them "not populating in the profile".
        var account = await _accounts.Find(a => a.Id == accountId).FirstOrDefaultAsync();
        if (account?.ClientId != null)
        {
            var clientUpdates = new List<UpdateDefinition<Client>>();
            if (dateOfBirth.HasValue)
                clientUpdates.Add(Builders<Client>.Update.Set(c => c.DateOfBirth, dateOfBirth));
            if (!string.IsNullOrWhiteSpace(medicalHistory))
                clientUpdates.Add(Builders<Client>.Update.Set(c => c.MedicalHistory, medicalHistory));
            if (!string.IsNullOrWhiteSpace(referralSource))
                clientUpdates.Add(Builders<Client>.Update.Set(c => c.ReferralSource, referralSource));

            if (clientUpdates.Count > 0)
            {
                await _clients.UpdateOneAsync(c => c.Id == account.ClientId,
                    Builders<Client>.Update.Combine(clientUpdates));
            }
        }
        return result.ModifiedCount > 0;
    }

    // ── Password reset ────────────────────────────────────────────────────────

    /// <summary>
    /// Anti-enumeration password-reset request. Returns <c>true</c> in all
    /// non-error cases — including when the email doesn't map to an account —
    /// so an attacker who probes the endpoint can't distinguish registered
    /// from unregistered addresses. Only when an account IS found do we
    /// persist a token and fire the email.
    ///
    /// Token shape: <c>Guid.NewGuid("N")</c> (32 hex chars, no dashes).
    /// Expiry: 24h, matching the verify-email TTL and the in-email copy.
    /// Re-requesting overwrites any pending token, which is the desired
    /// behaviour — only the latest link in the user's inbox should work.
    /// </summary>
    public async Task<bool> RequestPasswordResetAsync(string email)
    {
        if (string.IsNullOrWhiteSpace(email)) return true; // silent no-op, no enumeration leak

        // SPM-94: the original lookup used exact-match equality on Email, but
        // RegisterAsync historically stored the email as-typed (case + whitespace
        // preserved). A casing/whitespace mismatch silently hit the anti-enumeration
        // early-return below and no email was ever sent. Match case-insensitively on
        // a trimmed value using the same anchored Mongo regex equality the codebase
        // already uses elsewhere (e.g. AccountingService reimbursement lookups), so
        // EXISTING accounts with mixed-case stored emails resolve correctly.
        var canonicalEmail = email.Trim();
        var emailPattern = new MongoDB.Bson.BsonRegularExpression(
            $"^{System.Text.RegularExpressions.Regex.Escape(canonicalEmail)}$", "i");
        var account = await _accounts
            .Find(Builders<CustomerAccount>.Filter.Regex(a => a.Email, emailPattern))
            .FirstOrDefaultAsync();
        if (account == null)
        {
            return true; // anti-enumeration: same response shape as the success path
        }

        var token = Guid.NewGuid().ToString("N");
        var expiry = DateTime.UtcNow.AddHours(24);

        var update = Builders<CustomerAccount>.Update
            .Set(a => a.PasswordResetToken, token)
            .Set(a => a.PasswordResetExpiry, expiry)
            .Set(a => a.UpdatedAt, DateTime.UtcNow);

        await _accounts.UpdateOneAsync(a => a.Id == account.Id, update);

        // Fire-and-forget pattern (mirrors the verify-email path). EmailService
        // is a silent no-op when SMTP is disabled, so awaiting here is safe.
        await _emailService.SendPasswordResetEmailAsync(account.Email, account.FullName, token);
        return true;
    }

    /// <summary>
    /// True when a phone number is an obvious filler/placeholder and must NOT be
    /// used to match an existing client (e.g. 999999999, 000000000, sequential,
    /// or too short). Prevents cross-linking unrelated accounts.
    /// </summary>
    private static bool IsPlaceholderPhone(string? phone)
    {
        var digits = new string((phone ?? string.Empty).Where(char.IsDigit).ToArray());
        if (digits.Length < 7) return true;               // too short to be a real mobile
        if (digits.Distinct().Count() == 1) return true;  // all same digit (000..., 999...)
        if (digits is "1234567890" or "0123456789" or "123456789" or "12345678" or "1234567")
            return true;                                  // common sequential fillers
        return false;
    }

    /// <summary>Last 9 significant digits of a phone (drops country code / formatting)
    /// so numbers stored as "901234567" and "+84901234567" compare equal.</summary>
    private static string SignificantPhoneDigits(string? raw)
    {
        var digits = new string((raw ?? string.Empty).Where(char.IsDigit).ToArray());
        return digits.Length > 9 ? digits[^9..] : digits;
    }

    /// <summary>
    /// Returns which identifier (<c>"email"</c> or <c>"phone"</c>) already belongs to
    /// a registered <see cref="CustomerAccount"/>, or <c>null</c> if neither does.
    /// Used to steer a guest who already has an account toward logging in instead of
    /// booking as a guest (and creating a confusing duplicate). Email match is
    /// case-insensitive exact; phone match is by significant digits.
    /// </summary>
    public async Task<string?> MatchExistingAccountAsync(string? email, string? phone)
    {
        if (!string.IsNullOrWhiteSpace(email))
        {
            var pat = new MongoDB.Bson.BsonRegularExpression(
                $"^{System.Text.RegularExpressions.Regex.Escape(email.Trim())}$", "i");
            var byEmail = await _accounts
                .Find(Builders<CustomerAccount>.Filter.Regex(a => a.Email, pat))
                .AnyAsync();
            if (byEmail) return "email";
        }

        if (!string.IsNullOrWhiteSpace(phone) && !IsPlaceholderPhone(phone))
        {
            var target = SignificantPhoneDigits(phone);
            if (!string.IsNullOrEmpty(target))
            {
                var accountPhones = await _accounts
                    .Find(Builders<CustomerAccount>.Filter.And(
                        Builders<CustomerAccount>.Filter.Ne(a => a.PhoneNumber, null),
                        Builders<CustomerAccount>.Filter.Ne(a => a.PhoneNumber, "")))
                    .Project(a => a.PhoneNumber)
                    .ToListAsync();
                if (accountPhones.Any(p => SignificantPhoneDigits(p) == target)) return "phone";
            }
        }

        return null;
    }

    /// <summary>
    /// Consume a password-reset token and rotate the user's password.
    /// Returns <c>false</c> for any failure mode (missing / expired / re-used
    /// token, or password under the 8-char minimum) so the caller can surface
    /// a single generic error. On success the token + expiry are cleared,
    /// guaranteeing single use.
    /// </summary>
    public async Task<bool> ResetPasswordAsync(string token, string newPassword)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 8) return false;

        var account = await _accounts.Find(a =>
            a.PasswordResetToken == token &&
            a.PasswordResetExpiry > DateTime.UtcNow
        ).FirstOrDefaultAsync();

        if (account == null) return false;

        var update = Builders<CustomerAccount>.Update
            .Set(a => a.PasswordHash, PasswordHasher.Hash(newPassword))
            .Set(a => a.PasswordResetToken, (string?)null)
            .Set(a => a.PasswordResetExpiry, (DateTime?)null)
            // Setting a password via an emailed token also proves email ownership,
            // so activate/verify the account here. This is what makes migration
            // invites (which arrive unverified with no usable password) usable.
            .Set(a => a.EmailVerified, true)
            .Set(a => a.EmailVerificationToken, (string?)null)
            .Set(a => a.UpdatedAt, DateTime.UtcNow);

        var result = await _accounts.UpdateOneAsync(a => a.Id == account.Id, update);
        return result.ModifiedCount > 0;
    }

    // ── Migration: bulk activation invites ────────────────────────────────────
    // Creates a portal account (unverified, no usable password) for each eligible
    // client and emails them a 30-day activation link. Re-runs are safe: existing
    // accounts are skipped unless `resend` is set (which refreshes the token and
    // re-sends to accounts that haven't activated yet). `onlyClientId`/`onlyEmail`
    // let you target a single record for testing before the full send.
    public async Task<ActivationInviteResult> SendActivationInvitesAsync(
        string? onlyClientId, string? onlyEmail, bool resend)
    {
        var clients = await _clients.Find(_ => true).ToListAsync();

        if (!string.IsNullOrWhiteSpace(onlyClientId))
            clients = clients.Where(c => c.Id == onlyClientId).ToList();
        if (!string.IsNullOrWhiteSpace(onlyEmail))
            clients = clients.Where(c => string.Equals(c.Email, onlyEmail, StringComparison.OrdinalIgnoreCase)).ToList();

        var result = new ActivationInviteResult();

        foreach (var c in clients)
        {
            if (string.IsNullOrWhiteSpace(c.Email)) { result.NoEmail++; continue; }
            var email = c.Email.Trim().ToLowerInvariant();
            var token = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            var expiry = DateTime.UtcNow.AddDays(30);

            var existing = await _accounts.Find(a => a.Email == email).FirstOrDefaultAsync();
            if (existing == null)
            {
                var acct = new CustomerAccount
                {
                    FullName = c.FullName,
                    Email = email,
                    ClientId = c.Id,
                    // Random unusable hash — no login until they set a password.
                    PasswordHash = PasswordHasher.Hash(Guid.NewGuid().ToString("N")),
                    EmailVerified = false,
                    PasswordResetToken = token,
                    PasswordResetExpiry = expiry,
                };
                await _accounts.InsertOneAsync(acct);
                await _emailService.SendActivationEmailAsync(email, c.FullName, token);
                result.Created++;
            }
            else if (!existing.EmailVerified && resend)
            {
                await _accounts.UpdateOneAsync(a => a.Id == existing.Id,
                    Builders<CustomerAccount>.Update
                        .Set(a => a.PasswordResetToken, token)
                        .Set(a => a.PasswordResetExpiry, expiry));
                await _emailService.SendActivationEmailAsync(email, existing.FullName, token);
                result.Resent++;
            }
            else
            {
                result.Skipped++; // already activated, or unverified without resend
            }
        }

        return result;
    }

    // ── JWT ───────────────────────────────────────────────────────────────────
    // ── Google Sign-in / Sign-up ───────────────────────────────────────────────
    /// <inheritdoc />
    public async Task<(string token, CustomerAccount account, bool isNewUser)> SignInWithGoogleAsync(
        string googleId, string email, bool emailVerified, string? fullName)
    {
        if (string.IsNullOrWhiteSpace(googleId))
            throw new Exception("Missing Google account id.");
        if (string.IsNullOrWhiteSpace(email))
            throw new Exception("Google account has no email.");

        // Hard gate: Google must have verified the email. This is what prevents a
        // Google account with an unverified (spoofable) email from being linked to
        // — and thereby hijacking — an existing password account for that email.
        if (!emailVerified)
            throw new Exception("Your Google email is not verified, so it can't be used to sign in.");

        email = email.Trim().ToLowerInvariant();
        var emailPattern = new MongoDB.Bson.BsonRegularExpression(
            $"^{System.Text.RegularExpressions.Regex.Escape(email)}$", "i");

        // (1) Already-linked Google account → straight sign-in. Matching on the
        // stable googleId first means a later email change on the Google side
        // still resolves to the same local account.
        var account = await _accounts
            .Find(Builders<CustomerAccount>.Filter.Eq(a => a.GoogleId, googleId))
            .FirstOrDefaultAsync();

        if (account != null)
        {
            var t = GenerateJwt(account);
            return (t, account, false);
        }

        // (2) Existing account for this (verified) email → link Google to it.
        // Safe precisely because Google verified the email above: proof the
        // Google user controls the mailbox the password account is keyed on.
        account = await _accounts
            .Find(Builders<CustomerAccount>.Filter.Regex(a => a.Email, emailPattern))
            .FirstOrDefaultAsync();

        if (account != null)
        {
            var provider = string.IsNullOrWhiteSpace(account.AuthProvider)
                ? "password,google"
                : (account.AuthProvider.Contains("google") ? account.AuthProvider : account.AuthProvider + ",google");

            var update = Builders<CustomerAccount>.Update
                .Set(a => a.GoogleId, googleId)
                .Set(a => a.AuthProvider, provider)
                // Google-verified — clear any pending local verification too.
                .Set(a => a.EmailVerified, true)
                .Set(a => a.EmailVerificationToken, (string?)null)
                .Set(a => a.EmailVerificationExpiry, (DateTime?)null);
            await _accounts.UpdateOneAsync(a => a.Id == account.Id, update);

            account.GoogleId = googleId;
            account.AuthProvider = provider;
            account.EmailVerified = true;

            var t = GenerateJwt(account);
            return (t, account, false);
        }

        // (3) Brand-new account (sign-up). Auto-link to an existing CRM Client by
        // email (case-insensitive), mirroring RegisterAsync; otherwise create one.
        var linked = await _clients
            .Find(Builders<Client>.Filter.Regex(c => c.Email, emailPattern))
            .FirstOrDefaultAsync();

        string? clientId;
        if (linked != null)
        {
            clientId = linked.Id;
        }
        else
        {
            var newClient = new Client
            {
                FullName = string.IsNullOrWhiteSpace(fullName) ? email : fullName!,
                Email = email,
                ContactPlatform = "EMAIL"
            };
            await _clients.InsertOneAsync(newClient);
            clientId = newClient.Id;
        }

        var newAccount = new CustomerAccount
        {
            FullName = string.IsNullOrWhiteSpace(fullName) ? email : fullName!,
            Email = email,
            // Google-provisioned accounts have no user-chosen password. Store a
            // random, un-guessable BCrypt hash so the password-login path can
            // never succeed for them (and never NREs on a null hash) until the
            // user explicitly sets a password via the reset flow.
            PasswordHash = PasswordHasher.Hash(Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")),
            GoogleId = googleId,
            AuthProvider = "google",
            ClientId = clientId,
            EmailVerified = true,
            OnboardingCompleted = false
        };
        await _accounts.InsertOneAsync(newAccount);

        var token = GenerateJwt(newAccount);
        return (token, newAccount, true);
    }

    private string GenerateJwt(CustomerAccount account)
    {
        var tokenHandler = new JwtSecurityTokenHandler();
        var key = Encoding.ASCII.GetBytes(_jwtSecret);
        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, account.Id ?? ""),
                new Claim(ClaimTypes.Email, account.Email),
                new Claim(ClaimTypes.Name, account.FullName),
                new Claim(ClaimTypes.Role, "Customer"),
                new Claim("clientId", account.ClientId ?? "")
            }),
            Expires = DateTime.UtcNow.AddDays(30),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256Signature)
        };
        var token = tokenHandler.CreateToken(descriptor);
        return tokenHandler.WriteToken(token);
    }
}
