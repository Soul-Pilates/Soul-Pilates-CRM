using SoulPilates.SharedKernel;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SoulPilates.Modules.Scheduling.Contracts;

using Staff = SoulPilates.Modules.Staff.Contracts.Staff;

public interface ISchedulingService
{
    /// <summary>Paginated, filterable class/session list for the admin classes table.</summary>
    Task<PagedResult<ClassListDto>> ListClassesAsync(ClassListQuery query);

    /// <summary>Full class detail including attendee roster and instructor commission snapshot.</summary>
    Task<ClassDetailDto?> GetClassDetailAsync(string sessionId);

    /// <summary>Paginated, filterable booking list for the admin bookings table.</summary>
    Task<PagedResult<BookingListDto>> ListBookingsAsync(BookingListQuery query);

    // Existing
    Task<IEnumerable<CalendarSession>> GetSessionsAsync(DateTime start, DateTime end);
    Task<CalendarSession> CreateSessionAsync(CalendarSession session);
    Task<Attendance> BookClientAsync(string sessionId, string clientId, string? packageInstanceId);
    Task<bool> CheckInClientAsync(string attendanceId);
    Task<IEnumerable<Attendance>> GetBookingsForSessionAsync(string sessionId);

    /// <summary>
    /// Lightweight roster for the admin calendar: attendee names/status plus an
    /// invoice-reconciled <c>StillOwes</c> flag, used to glow a finished class
    /// that still has an un-checked-out / unpaid attendee.
    /// </summary>
    Task<IEnumerable<SessionRosterDto>> GetSessionRosterAsync(string sessionId);

    /// <summary>
    /// Returns the full booking history for a single client, newest first,
    /// already enriched with session + instructor display data so the
    /// client-profile UI doesn't have to round-trip per row.
    ///
    /// <para>
    /// Used by the admin client-profile page (P4 follow-up). Excludes
    /// CANCELLED attendances by default; pass <paramref name="includeCancelled"/> = true
    /// to surface them too. Caller is responsible for paging if needed — the
    /// projection is bounded to <paramref name="limit"/> rows.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<ClientBookingHistoryRow>> GetBookingHistoryForClientAsync(
        string clientId, int limit = 50, bool includeCancelled = false, int offset = 0);

    Task<bool> UpdateAttendanceStatusAsync(string attendanceId, string status);

    /// <summary>Hard-removes an attendee from a class (booking mistake): refunds credit, deletes the row, frees the seat.</summary>
    Task<bool> RemoveAttendanceAsync(string attendanceId);

    Task<bool> UpdateAttendanceFlagsAsync(string attendanceId, bool isFreeClass, bool countsTowardsCommission);

    /// <summary>
    /// Collect a studio payment for a booking. Creates a linked Invoice + Payment,
    /// updates the Attendance's AmountPaid / AmountDueAtStudio, and returns a
    /// summary object for the frontend. Allows custom amounts with a mandatory
    /// reason when the amount differs from the snapshot price.
    /// <para>
    /// When <paramref name="paymentSplits"/> is supplied (≥1 line), the collected
    /// <paramref name="amount"/> is recorded as several Payment ledger entries —
    /// one per {method, amount} tender line, validated to sum to
    /// <paramref name="amount"/> — so each income stream is credited its real
    /// share. When it is null/empty the whole amount is recorded once against
    /// <paramref name="paymentMethod"/> exactly as before (back-compat).
    /// </para>
    /// </summary>
    /// <param name="discountAmount">
    /// SPM — Optional discount applied at Collect time. <paramref name="amount"/>
    /// stays the NET amount actually collected; when this is supplied (&gt; 0) the
    /// created invoice records a real TotalDiscount/LineDiscount line (gross =
    /// amount + discountAmount) instead of silently dropping the discount.
    /// Ignored when adding a payment to an already-existing linked invoice.
    /// </param>
    Task<object> CollectStudioPaymentAsync(
        string attendanceId, decimal amount, string paymentMethod,
        string? notes, IInvoiceService invoiceService, int? attendingSeats = null,
        IReadOnlyList<PaymentSplitLine>? paymentSplits = null,
        decimal? discountAmount = null);

    /// <summary>
    /// Atomic POS walk-in class checkout: validates capacity, creates Attendance
    /// (WALK_IN, BOOKED), creates a linked Invoice + Payment, and increments
    /// session CurrentBookings. Returns the full result for the POS confirmation.
    /// </summary>
    Task<object> WalkInCheckoutAsync(
        string sessionId, string clientId, decimal amount,
        string paymentMethod, string? notes,
        IInvoiceService invoiceService,
        string? packageInstanceId = null,
        decimal? referralDiscountPct = null);

    // Public booking
    Task<IEnumerable<CalendarSession>> GetPublicScheduleAsync(DateTime start, DateTime end, string? format, string? instructorId = null);
    /// <summary>
    /// Reserves a seat (or multi-seat block for GROUP sessions) on a calendar
    /// session. Quantity defaults to 1; PRIVATE sessions clamp to 1 server-side.
    /// Throws <c>BOOKING.INSUFFICIENT_CAPACITY</c> when the requested quantity
    /// exceeds remaining spots.
    /// </summary>
    Task<Attendance> ReserveSpotAsync(string sessionId, string clientId, string clientName, string clientPhone, string? clientEmail, string? packageInstanceId, string? goals = null, string? equipmentType = null, int quantity = 1, string? marketingSource = null, string? marketingDetail = null, string? promoCode = null, string? offerType = null);

    /// <summary>
    /// Marketing-attribution breakdown of ONLINE bookings booked within [from, to):
    /// each source (instagram, tiktok, google, referral, direct/unknown, …) with its
    /// booking count. Cancelled/abandoned reservations are excluded.
    /// </summary>
    Task<List<(string Source, int Count)>> GetBookingSourceBreakdownAsync(DateTime from, DateTime to);

    /// <summary>
    /// Immediately release a RESERVED attendance — cancels the row and
    /// decrements <c>CurrentBookings</c> by the attendance's quantity.
    /// Used by the checkout page's <c>sendBeacon</c> on unload and by the
    /// background cleanup job for expired reservations.
    /// Returns true when the reservation was found and released.
    /// </summary>
    Task<bool> ReleaseReservationAsync(string attendanceId, string? clientId = null);

    /// <summary>
    /// Sweep all RESERVED attendances older than <paramref name="expiryMinutes"/>
    /// and release their capacity slots. Called periodically by
    /// <c>ReservationCleanupBackgroundService</c>.
    /// Returns the number of reservations cleaned up.
    /// </summary>
    Task<int> CleanupExpiredReservationsAsync(int expiryMinutes);

    Task<Attendance?> GetByReferenceAsync(string bookingReference);

    // Admin enhancements
    Task<CalendarSession?> GetSessionByIdAsync(string sessionId);

    /// <summary>
    /// True when <paramref name="clientId"/> has a live (not cancelled / rescheduled-away) booking on at
    /// least one session taught by <paramref name="instructorId"/>. Used to scope an instructor's
    /// access to client profiles to clients actually booked into their own classes.
    /// </summary>
    Task<bool> HasClientBookedInstructorAsync(string instructorId, string clientId);
    Task<bool> CancelSessionAsync(string sessionId);
    Task<bool> BlockTimeSlotAsync(CalendarSession blockedSlot);
    Task<bool> UnblockTimeSlotAsync(string sessionId);

    /// <summary>
    /// SPM-70 — "Block this class": flip a REAL session's Status to BLOCKED (so it
    /// leaves the public booking page and refuses reservations) and back to
    /// SCHEDULED, WITHOUT deleting it. SPM-117: blocking is allowed even when the
    /// session has non-cancelled bookings; those bookings are left untouched.
    /// </summary>
    Task<bool> SetSessionBlockedAsync(string sessionId, bool blocked);

    /// <summary>
    /// SPM — set or clear the per-session instructor commission override.
    /// A non-null <paramref name="amount"/> pins the instructor's commission for
    /// this class to that exact VND value; null clears it (revert to computed).
    /// </summary>
    Task<bool> SetSessionCommissionOverrideAsync(string sessionId, decimal? amount);
    Task<bool> UpdateSessionAsync(string sessionId, CalendarSession updated);
    Task<Attendance> AdminAddStudentAsync(string sessionId, string clientId, string clientName, string? clientPhone, int quantity = 1);

    /// <summary>
    /// Split a multi-seat "book for N" attendance into separate single-seat rows so
    /// each person can be checked out and paid for individually. The original row is
    /// reduced to one seat and one new row is created per additional person. Only
    /// valid for unpaid, pay-at-studio bookings; capacity is unchanged.
    /// </summary>
    Task<List<Attendance>> SplitBookingAsync(string attendanceId, List<SplitSeatDto> extraPeople);

    /// <summary>
    /// Adjust the seat quantity of an EXISTING attendee on a session in place — the
    /// class-detail panel's inline seat stepper (card cmskphkyx…). Grows/shrinks the
    /// booking while keeping the session's <c>CurrentBookings</c> ("X/Y booked") and the
    /// attendee's credit / pay-at-studio charge in lock-step. Guards a minimum of one
    /// seat, the PRIVATE duo cap (2 — lifting a 1-on-1 slot's Capacity 1→2 when needed),
    /// and remaining capacity; refuses cash/card-paid and bring-a-friend rows. On a
    /// package-credit booking it debits (grow) or partially refunds (shrink) the seat
    /// delta; on a pay-at-studio booking it re-snapshots the amount due. Returns the
    /// updated attendance.
    /// </summary>
    Task<Attendance> AdjustAttendeeQuantityAsync(string sessionId, string attendanceId, int newQuantity);

    /// <summary>
    /// Instructor-safe, read-only client profile (contact / health / visit history,
    /// NO financial data) for the instructor PWA roster.
    /// </summary>
    Task<InstructorClientProfileDto?> GetAttendeeProfileAsync(string clientId);

    /// <summary>
    /// Remove an attendee ONLY if their booking is on the given session (ownership-
    /// safe variant for the instructor PWA). Returns false if the attendance is not
    /// found on that session.
    /// </summary>
    Task<bool> RemoveAttendanceFromSessionAsync(string sessionId, string attendanceId);

    /// <summary>
    /// SPM-79 — Admin reschedule of an existing booking to a different session.
    /// Moves the BOOKED attendance off its current session and onto
    /// <paramref name="newSessionId"/> (carrying over the original payment/credit),
    /// adjusts both sessions' CurrentBookings, promotes the old session's waitlist,
    /// and emails the customer. Validates the target session exists, has capacity,
    /// is in the future, and shares the same format. Unlike the customer flow this
    /// BYPASSES the cancellation/reschedule policy (no late-reschedule toggle, no
    /// monthly caps, no eligible-payment-method check).
    /// </summary>
    Task<object> AdminRescheduleBookingAsync(string attendanceId, string newSessionId);

    // Customer Booking Portal
    Task<ClassBlueprint?> GetBlueprintByIdAsync(string? blueprintId);
    Task<Staff?> GetInstructorByIdAsync(string? instructorId);
    Task<IEnumerable<Staff>> GetActiveInstructorsAsync();

    // Class Blueprint admin CRUD (Phase 8)
    Task<IEnumerable<ClassBlueprint>> GetAllBlueprintsAsync();
    Task<ClassBlueprint> CreateBlueprintAsync(ClassBlueprint blueprint);
    Task<bool> UpdateBlueprintAsync(string id, ClassBlueprint blueprint);
    Task<bool> DeleteBlueprintAsync(string id);
    Task<bool> UpdateBlueprintImageAsync(string id, string field, string? url);
    Task<IEnumerable<ClassBlueprint>> GetFeaturedBlueprintsAsync();
    Task<bool> SetBlueprintFeaturedAsync(string id, bool isFeatured);

    // ── V2: Blueprint-driven Materialisation ─────────────────────────────

    /// <summary>
    /// Materialise sessions from a single blueprint's <see cref="ClassBlueprint.WeeklySlots"/>
    /// for the next <paramref name="horizonDays"/> days. Idempotent: skips dates
    /// that already have a session for the same blueprint + slot pattern.
    /// Respects company holidays, exception dates, and validity windows.
    /// </summary>
    Task<int> MaterialiseFromBlueprintAsync(string blueprintId, int horizonDays, DateTime nowUtc);

    /// <summary>
    /// Materialise sessions from ALL active blueprints across the rolling horizon.
    /// Called by the background service on each tick.
    /// </summary>
    Task<(int BlueprintsProcessed, int SessionsCreated)> MaterialiseAllBlueprintsAsync(int horizonDays, DateTime nowUtc);

    /// <summary>
    /// Sync (update in-place) existing future sessions that were materialised from
    /// <paramref name="blueprint"/> according to the caller-supplied
    /// <paramref name="options"/>.
    ///
    /// <para>Rules:</para>
    /// <list type="bullet">
    ///   <item><c>Origin = MANUAL</c> sessions are NEVER touched.</item>
    ///   <item>Sessions whose <c>StartTime</c> is before <c>options.FromUtc</c> (default: now) are NEVER touched.</item>
    ///   <item><c>IsOverride</c> sessions are only touched when <c>options.IncludeOverrides</c> is true.</item>
    ///   <item>Slot matching is done on (DayOfWeek × TimeOfDay); when a slot is unambiguously
    ///         moved to a new time on the same day the session's StartTime / EndTime are updated.</item>
    /// </list>
    /// </summary>
    Task<BlueprintSyncResult> SyncBlueprintSessionsAsync(
        string blueprintId,
        ClassBlueprint blueprint,
        BlueprintSyncOptions options);

    // ── V2: Calendar Operations ──────────────────────────────────────────

    /// <summary>
    /// Admin creates an ad-hoc session not derived from any blueprint.
    /// Sets <c>Origin = "MANUAL"</c>.
    /// </summary>
    Task<CalendarSession> CreateManualSessionAsync(CalendarSession session);

    /// <summary>
    /// Override a materialised session: reschedule time, swap instructor,
    /// change capacity, etc. Sets <c>IsOverride = true</c> and
    /// <c>Origin = "OVERRIDE"</c> with an optional note.
    /// </summary>
    Task<bool> OverrideSessionAsync(string sessionId, CalendarSession updated, string? note);

    /// <summary>
    /// Get all sessions for a specific date (studio-local). Used by
    /// the admin day-view calendar.
    /// </summary>
    Task<IEnumerable<CalendarSession>> GetSessionsByDateAsync(DateTime date);

    // ── V2: Freelance Flow ───────────────────────────────────────────────

    /// <summary>
    /// Create a freelance rental session. Sets <c>Origin = "FREELANCE"</c>,
    /// <c>IsFreelance = true</c>, and links the freelance package + staff.
    /// </summary>
    Task<CalendarSession> CreateFreelanceSessionAsync(CalendarSession session);

    /// <summary>
    /// Mark a freelance session as completed and debit the studio's freelance
    /// credits based on format: group = headcount credits, private = 1 credit.
    /// For single-class rentals, returns the checkout invoice created from the
    /// finalized headcount.
    /// </summary>
    Task<StudioRentalFinalizeResultDto?> CompleteFreelanceSessionAsync(string sessionId, int headcount);
}

/// <summary>
/// Flat projection of an <see cref="Attendance"/> joined with its session +
/// instructor data, sized for direct rendering in the admin client-profile
/// session-history table. Lives next to the service interface because it's a
/// service-shaped DTO (not a wire DTO).
/// </summary>
public sealed record ClientBookingHistoryRow(
    string AttendanceId,
    string? CalendarSessionId,
    DateTime BookedAt,
    DateTime? SessionStartTime,
    DateTime? SessionEndTime,
    string? ClassName,
    string? Format,
    string? InstructorName,
    string? InstructorPhotoUrl,
    string Status,
    string? BookingReference,
    // ── Payment bridge fields ──
    string? PaymentMethod,
    decimal? AmountPaid,
    decimal? AmountDueAtStudio,
    bool IsFreeClass,
    // ── Seat quantity (defaults to 1 for legacy rows) ──
    int Quantity = 1);
