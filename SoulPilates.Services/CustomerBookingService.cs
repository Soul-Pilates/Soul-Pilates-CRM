using MongoDB.Driver;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Core.Notifications;

namespace SoulPilates.Services;

public sealed class CustomerBookingService : ICustomerBookingService
{
    private readonly IRescheduleHistory _history;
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

    public CustomerBookingService(
        MongoDbContext dbContext,
        IRescheduleHistory history,
        IEmailService emailService,
        ISettingsService settingsService,
        IWalletService walletService,
        IWaitlistService waitlistService,
        INotificationPublisher notifications)
    {
        _history = history;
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
    }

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
                    $"[CustomerBookingService] Waitlist promotion failed for session {session.Id} after client {clientId} released {seats} seat(s); partial cancel itself succeeded. {ex.Message}");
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
                $"[CustomerBookingService] Waitlist promotion failed for session {session.Id} after client {clientId} cancelled; cancel itself succeeded. {ex.Message}");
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
        await _history.RecordAsync(clientId, attendanceId);

        // 6. Promote waitlist on original session (slot freed up)
        try { await _waitlistService.TryPromoteNextAsync(originalSession.Id!); }
        catch (Exception ex)
        {
            Console.Error.WriteLine(
                $"[CustomerBookingService] Waitlist promotion after reschedule failed for session {originalSession.Id}: {ex.Message}");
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

        var usage = await _history.GetUsageAsync(clientId);
        if (usage == null)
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
        var usedThisMonth = usage
            .Count(d => d.Year == now.Year && d.Month == now.Month);
        var remaining = Math.Max(0, max - usedThisMonth);
        return (remaining > 0, remaining, max);
    }

    /// <summary>
    /// Admin action: reset the customer's late-reschedule grace so they can
    /// use it again. Clears both the monthly usage dates and the per-booking list.
    /// </summary>
    public Task<bool> ResetRescheduleGraceAsync(string clientId) => _history.ResetAsync(clientId);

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

}
