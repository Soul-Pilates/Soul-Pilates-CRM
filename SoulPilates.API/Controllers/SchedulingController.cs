using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Exceptions;
using SoulPilates.Core.Interfaces;
using SoulPilates.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SoulPilates.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class SchedulingController : ControllerBase
{
    private readonly ISchedulingService _schedulingService;
    private readonly IWalletService _walletService;
    private readonly IInvoiceService _invoiceService;
    private readonly IStaffService _staffService;

    public SchedulingController(ISchedulingService schedulingService, IWalletService walletService, IInvoiceService invoiceService, IStaffService staffService)
    {
        _schedulingService = schedulingService;
        _walletService = walletService;
        _invoiceService = invoiceService;
        _staffService = staffService;
    }

    /// <summary>
    /// Lightweight staff directory (id / name / role / active only — NO salary,
    /// rates or bank details) for populating instructor dropdowns. Accessible to
    /// front-desk roles so receptionists can assign/see instructors on classes.
    /// </summary>
    [HttpGet("instructors")]
    [Authorize(Roles = "Admin,Manager,Receptionist,HeadInstructor,Instructor")]
    public async Task<IActionResult> GetInstructorDirectory()
    {
        var staff = await _staffService.GetAllStaffAsync();
        return Ok(staff.Select(s => new { id = s.Id, name = s.Name, role = s.Role, isActive = s.IsActive }));
    }

    /// <summary>Paginated, filterable booking list for the admin bookings table.</summary>
    [HttpGet("bookings")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor,Accountant")]
    public async Task<IActionResult> ListBookings([FromQuery] BookingListQuery query)
    {
        var result = await _schedulingService.ListBookingsAsync(query);
        return Ok(result);
    }

    /// <summary>Paginated, filterable class/session list for the admin classes table.</summary>
    [HttpGet("classes")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor,Accountant")]
    public async Task<IActionResult> ListClasses([FromQuery] ClassListQuery query)
    {
        var result = await _schedulingService.ListClassesAsync(query);
        return Ok(result);
    }

    /// <summary>Full class detail including attendee roster and instructor commission snapshot.</summary>
    [HttpGet("class/{sessionId}")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor,Accountant")]
    public async Task<IActionResult> GetClassDetail(string sessionId)
    {
        var detail = await _schedulingService.GetClassDetailAsync(sessionId);
        if (detail is null) return NotFound(new { message = "Class session not found." });
        return Ok(detail);
    }

    /// <summary>
    /// Marketing-attribution breakdown of online bookings (instagram, tiktok, google,
    /// referral, direct, …) between two dates (yyyy-MM-dd, inclusive of `from`,
    /// exclusive of the day after `to`).
    /// </summary>
    [HttpGet("bookings/sources")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor,Accountant,Manager")]
    public async Task<IActionResult> GetBookingSources([FromQuery] string? from, [FromQuery] string? to)
    {
        var f = DateTime.TryParse(from, out var pf) ? pf.Date : DateTime.UtcNow.Date.AddDays(-30);
        var t = DateTime.TryParse(to, out var pt) ? pt.Date.AddDays(1) : DateTime.UtcNow.Date.AddDays(1);
        var rows = await _schedulingService.GetBookingSourceBreakdownAsync(f, t);
        var total = rows.Sum(r => r.Count);
        return Ok(new
        {
            total,
            sources = rows.Select(r => new { source = r.Source, count = r.Count }),
        });
    }

    /// <summary>CSV export of bookings matching the same filters.</summary>
    [HttpGet("bookings/export/csv")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor,Accountant")]
    public async Task<IActionResult> ExportBookingsCsv([FromQuery] BookingListQuery query)
    {
        query.Limit = 10000;
        query.Page = 1;
        var result = await _schedulingService.ListBookingsAsync(query);
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("BookingRef,Client,Class,Instructor,BookedAt,SessionDate,Status,PaymentMethod,PaymentStatus,AmountPaid,AmountDue,Source");
        foreach (var b in result.Items)
        {
            sb.AppendLine($"\"{b.BookingReference}\",\"{b.ClientName}\",\"{b.ClassName}\",\"{b.InstructorName}\",{b.BookedAt:yyyy-MM-dd},{b.SessionStartTime:yyyy-MM-dd HH:mm},{b.Status},{b.PaymentMethod ?? ""},{b.PaymentStatus},{b.AmountPaid},{b.AmountDueAtStudio},{b.BookingSource}");
        }
        return File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"bookings-{DateTime.UtcNow:yyyyMMdd}.csv");
    }

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Get([FromQuery] DateTime start, [FromQuery] DateTime end)
    {
        var sessions = await _schedulingService.GetSessionsAsync(start, end);

        // SPM-91 — unauthenticated callers must not see private sessions. Mirror
        // GetPublicScheduleAsync's keep-legacy/missing-true semantics: exclude only
        // sessions explicitly marked IsPublic == false. Authenticated staff (admin
        // calendar) still receive private sessions.
        if (User.Identity?.IsAuthenticated != true)
        {
            sessions = sessions.Where(s => s.IsPublic);
        }

        return Ok(sessions);
    }
    
    [HttpPost("session")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor")]
    public async Task<IActionResult> CreateSession([FromBody] CalendarSession session)
    {
        var created = await _schedulingService.CreateSessionAsync(session);
        return Ok(created);
    }

    [HttpPost("book")]
    [Authorize]
    public async Task<IActionResult> Book([FromQuery] string sessionId, [FromQuery] string clientId)
    {
        bool authSuccess = await _walletService.DeductCreditAsync(clientId, "GROUP", "temp_booking");
        if (!authSuccess) return BadRequest(new { message = "Insufficient active credits for this format." });

        try {
            var attendance = await _schedulingService.BookClientAsync(sessionId, clientId, null);
            return Ok(attendance);
        } catch (Exception ex) {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPut("check-in/{attendanceId}")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor,Instructor")]
    public async Task<IActionResult> CheckIn(string attendanceId)
    {
        var success = await _schedulingService.CheckInClientAsync(attendanceId);
        if (!success) return NotFound();
        return Ok(new { message = "Checked in inside the studio successfully!" });
    }

    [HttpGet("session/{sessionId}/bookings")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor,Instructor")]
    public async Task<IActionResult> GetSessionBookings(string sessionId)
    {
        if (IsPlainInstructor())
        {
            var denied = await DenyIfNotOwnSessionAsync(sessionId);
            if (denied != null) return denied;
            var own = await _schedulingService.GetBookingsForSessionAsync(sessionId);
            // Names / seats / status only — no phone, email, payment or package details.
            return Ok(own.Select(b => new
            {
                id = b.Id,
                clientId = b.ClientId,
                clientName = b.ClientName,
                status = b.Status,
                quantity = b.Quantity,
                calendarSessionId = b.CalendarSessionId,
            }));
        }

        var bookings = await _schedulingService.GetBookingsForSessionAsync(sessionId);
        return Ok(bookings);
    }

    /// <summary>True only for a regular Instructor — never Admin / Manager / Receptionist / Head Instructor / Accountant / Owner.</summary>
    private bool IsPlainInstructor() =>
        User.IsInRole("Instructor")
        && !User.IsInRole("Admin") && !User.IsInRole("SuperAdmin") && !User.IsInRole("Owner")
        && !User.IsInRole("Manager") && !User.IsInRole("Receptionist")
        && !User.IsInRole("HeadInstructor") && !User.IsInRole("Accountant");

    /// <summary>Returns a 403/404 result when a plain instructor asks about a session they don't teach; null when allowed.</summary>
    private async Task<IActionResult?> DenyIfNotOwnSessionAsync(string sessionId)
    {
        var staffId = User.FindFirst("staff_id")?.Value;
        if (string.IsNullOrWhiteSpace(staffId))
            return StatusCode(403, new { message = "No staff profile is linked to this account." });
        var session = await _schedulingService.GetSessionByIdAsync(sessionId);
        if (session == null) return NotFound(new { message = "Session not found." });
        if (!string.Equals(session.InstructorId, staffId, StringComparison.Ordinal))
            return StatusCode(403, new { message = "You can only view bookings for your own sessions." });
        return null;
    }

    /// <summary>
    /// Lightweight roster for the admin calendar — attendee chips plus an
    /// invoice-reconciled <c>stillOwes</c> flag driving the finished-class
    /// "needs checkout" glow.
    /// </summary>
    [HttpGet("session/{sessionId}/roster")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor,Instructor")]
    public async Task<IActionResult> GetSessionRoster(string sessionId)
    {
        if (IsPlainInstructor())
        {
            var denied = await DenyIfNotOwnSessionAsync(sessionId);
            if (denied != null) return denied;
            var restricted = (await _schedulingService.GetSessionRosterAsync(sessionId)).ToList();
            foreach (var r in restricted) InstructorClientRedaction.Apply(r);
            return Ok(restricted);
        }

        var roster = await _schedulingService.GetSessionRosterAsync(sessionId);
        return Ok(roster);
    }

    /// <summary>
    /// Returns the most recent <paramref name="limit"/> attendances for a
    /// client, joined with session + instructor data, newest first. Used by
    /// the admin client-profile page's session-history table.
    /// </summary>
    [HttpGet("client/{clientId}/bookings")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor")]
    public async Task<IActionResult> GetClientBookings(
        string clientId,
        [FromQuery] int limit = 50,
        [FromQuery] bool includeCancelled = false,
        [FromQuery] int offset = 0)
    {
        var rows = await _schedulingService.GetBookingHistoryForClientAsync(clientId, limit, includeCancelled, offset);
        // Project to camelCase wire shape that matches the Astro client-profile
        // page's existing template (className / instructorName / sessionStartTime).
        return Ok(rows.Select(r => new
        {
            attendanceId = r.AttendanceId,
            calendarSessionId = r.CalendarSessionId,
            bookedAt = r.BookedAt,
            sessionStartTime = r.SessionStartTime,
            sessionEndTime = r.SessionEndTime,
            className = r.ClassName,
            format = r.Format,
            instructorName = r.InstructorName,
            instructorPhotoUrl = r.InstructorPhotoUrl,
            status = r.Status,
            bookingReference = r.BookingReference,
            // ── Payment bridge ──
            paymentMethod = r.PaymentMethod,
            amountPaid = r.AmountPaid,
            amountDueAtStudio = r.AmountDueAtStudio,
            isFreeClass = r.IsFreeClass,
            // ── Seat count ──
            quantity = r.Quantity,
        }));
    }

    [HttpPatch("booking/{bookingId}/status")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor,Instructor")]
    public async Task<IActionResult> UpdateBookingStatus(string bookingId, [FromBody] StatusUpdateRequest request)
    {
        var success = await _schedulingService.UpdateAttendanceStatusAsync(bookingId, request.Status);
        if (!success) return NotFound();
        return Ok(new { message = "Status updated." });
    }

    /// <summary>
    /// Hard-remove an attendee from a class (booking mistake). Refunds any package
    /// credit, deletes the attendance, and frees the seat. Admin/Receptionist only.
    /// </summary>
    [HttpDelete("booking/{bookingId}")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor")]
    public async Task<IActionResult> RemoveBooking(string bookingId)
    {
        var success = await _schedulingService.RemoveAttendanceAsync(bookingId);
        if (!success) return NotFound();
        return Ok(new { message = "Attendee removed from class." });
    }

    [HttpPatch("booking/{bookingId}/flags")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor,Instructor")]
    public async Task<IActionResult> UpdateBookingFlags(string bookingId, [FromBody] FlagUpdateRequest request)
    {
        var success = await _schedulingService.UpdateAttendanceFlagsAsync(bookingId, request.IsFreeClass, request.CountsTowardsCommission);
        if (!success) return NotFound();
        return Ok(new { message = "Flags updated." });
    }

    /// <summary>
    /// Collect a studio payment for a specific booking. Creates a linked
    /// Invoice + Payment and updates the Attendance's AmountPaid / AmountDueAtStudio.
    /// Used by the calendar roster and client-profile "Collect" buttons.
    /// </summary>
    [HttpPost("booking/{attendanceId}/collect-payment")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor")]
    public async Task<IActionResult> CollectBookingPayment(
        string attendanceId, [FromBody] CollectBookingPaymentRequest request)
    {
        try
        {
            var result = await _schedulingService.CollectStudioPaymentAsync(
                attendanceId, request.Amount, request.PaymentMethod,
                request.Notes, _invoiceService, request.AttendingSeats,
                request.PaymentSplits, request.DiscountAmount);
            return Ok(result);
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// SPM-79 — Admin reschedule of an existing booking to a different session.
    /// Moves the BOOKED attendance onto the target session, adjusts both sessions'
    /// CurrentBookings, promotes the old session's waitlist and emails the customer.
    /// Bypasses the customer cancellation/reschedule policy caps.
    /// </summary>
    [HttpPost("booking/{attendanceId}/reschedule")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor")]
    public async Task<IActionResult> RescheduleBooking(
        string attendanceId, [FromBody] AdminRescheduleBookingRequest request)
    {
        try
        {
            var result = await _schedulingService.AdminRescheduleBookingAsync(attendanceId, request.NewSessionId);
            return Ok(result);
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Returns upcoming sessions for a given class blueprint, with availability info.
    /// Used by the POS session picker modal when a CLASS tile is clicked.
    /// </summary>
    [HttpGet("sessions-for-blueprint/{blueprintId}")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor")]
    public async Task<IActionResult> GetSessionsForBlueprint(string blueprintId)
    {
        var now = DateTime.UtcNow;
        var sessions = await _schedulingService.GetSessionsAsync(now, now.AddDays(14));
        var matching = sessions
            .Where(s => s.ClassBlueprintId == blueprintId
                && s.Status == "SCHEDULED"
                && string.IsNullOrWhiteSpace(s.BlockedReason))
            .OrderBy(s => s.StartTime)
            .Take(30)
            .Select(s => new
            {
                id = s.Id,
                className = s.ClassName,
                instructorName = s.InstructorName,
                startTime = s.StartTime,
                endTime = s.EndTime,
                format = s.Format,
                capacity = s.Capacity,
                currentBookings = s.CurrentBookings,
                spotsLeft = Math.Max(0, s.Capacity - s.CurrentBookings),
                dropInPrice = s.DropInPrice ?? 0m,
            })
            .ToList();
        return Ok(matching);
    }

    /// <summary>
    /// Atomic POS walk-in class checkout: validates capacity, creates Attendance
    /// (WALK_IN, BOOKED), creates linked Invoice + Payment, increments session
    /// bookings. Used when a receptionist sells a class at POS.
    /// </summary>
    [HttpPost("walk-in-checkout")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor")]
    public async Task<IActionResult> WalkInCheckout([FromBody] WalkInCheckoutRequest request)
    {
        try
        {
            var result = await _schedulingService.WalkInCheckoutAsync(
                request.SessionId, request.ClientId, request.Amount,
                request.PaymentMethod, request.Notes, _invoiceService,
                request.PackageInstanceId, request.ReferralDiscountPct);
            return Ok(result);
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpDelete("session/{id}")]
    [Authorize(Roles = "Admin,Manager")]
    public async Task<IActionResult> CancelSession(string id)
    {
        var success = await _schedulingService.CancelSessionAsync(id);
        if (!success) return NotFound(new { message = "Session not found." });
        return Ok(new { message = "Session cancelled and credits refunded where applicable." });
    }

    [HttpPost("session/{id}/add-student")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor")]
    public async Task<IActionResult> AddStudent(string id, [FromBody] AddStudentRequest request)
    {
        try
        {
            var attendance = await _schedulingService.AdminAddStudentAsync(
                id, request.ClientId, request.ClientName, request.ClientPhone, request.Quantity);
            return Ok(attendance);
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Split a multi-seat "book for N" booking into separate single-seat bookings
    /// so each person can be checked out / paid individually. The caller resolves
    /// each additional person to a real client first (search or quick walk-in add).
    /// </summary>
    [HttpPost("booking/{attendanceId}/split")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor")]
    public async Task<IActionResult> SplitBooking(string attendanceId, [FromBody] SplitBookingRequest request)
    {
        try
        {
            var created = await _schedulingService.SplitBookingAsync(attendanceId, request.People ?? new());
            return Ok(new { message = "Booking split into individual bookings.", createdIds = created.Select(a => a.Id) });
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Adjust the seat quantity of an existing attendee on a session in place — the
    /// class-detail panel's inline seat stepper (card cmskphkyx…). Grows/shrinks the
    /// booking, updating the "X/Y booked" count and the attendee's credit / pay-at-studio
    /// charge together. Bounded by remaining capacity (PRIVATE = duo cap of 2) and a
    /// minimum of one seat.
    /// </summary>
    [HttpPatch("session/{id}/attendee/{attendanceId}/quantity")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor")]
    public async Task<IActionResult> AdjustAttendeeQuantity(string id, string attendanceId, [FromBody] AdjustQuantityRequest request)
    {
        try
        {
            var attendance = await _schedulingService.AdjustAttendeeQuantityAsync(id, attendanceId, request.Quantity);
            return Ok(attendance);
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPut("session/{id}")]
    [Authorize(Roles = "Admin,Manager,Receptionist,HeadInstructor")]
    public async Task<IActionResult> UpdateSession(string id, [FromBody] CalendarSession session)
    {
        var success = await _schedulingService.UpdateSessionAsync(id, session);
        if (!success) return NotFound(new { message = "Session not found." });
        return Ok(new { message = "Session updated successfully." });
    }

    [HttpPost("session/block")]
    [Authorize(Roles = "Admin,Manager")]
    public async Task<IActionResult> BlockTimeSlot([FromBody] CalendarSession blockedSlot)
    {
        await _schedulingService.BlockTimeSlotAsync(blockedSlot);
        return Ok(new { message = "Time slot blocked successfully." });
    }

    /// <summary>
    /// Remove a blocked time slot. Hard-deletes the document rather than
    /// setting Status = CANCELLED, because blocked slots have no attendances
    /// or credits to refund — they are purely visual calendar markers.
    /// </summary>
    [HttpDelete("session/{id}/unblock")]
    [Authorize(Roles = "Admin,Manager,Receptionist,HeadInstructor")]
    public async Task<IActionResult> UnblockTimeSlot(string id)
    {
        var success = await _schedulingService.UnblockTimeSlotAsync(id);
        if (!success) return NotFound(new { message = "Blocked slot not found." });
        return Ok(new { message = "Block removed successfully." });
    }

    /// <summary>
    /// SPM-70 — "Block this class": flip a REAL session's Status to BLOCKED (so it
    /// leaves the public booking page and refuses reservations) and back again,
    /// without deleting the document. SPM-117: allowed even when the session has
    /// non-cancelled bookings; those bookings are left untouched.
    /// </summary>
    [HttpPatch("session/{id}/block-status")]
    [Authorize(Roles = "Admin,Manager,Receptionist,HeadInstructor")]
    public async Task<IActionResult> SetSessionBlockStatus(string id, [FromBody] SessionBlockStatusRequest request)
    {
        var success = await _schedulingService.SetSessionBlockedAsync(id, request.Blocked);
        if (!success) return NotFound(new { message = "Session not found or already in the requested state." });
        return Ok(new { message = request.Blocked ? "Class blocked." : "Class unblocked." });
    }

    /// <summary>
    /// SPM — set or clear a per-class instructor commission override. When
    /// <see cref="SessionCommissionOverrideRequest.Amount"/> is non-null, the
    /// session's instructor earns exactly that VND amount for teaching this class
    /// (replacing the normal rate/tier computation); null clears it and reverts to
    /// the computed rate/tier. Admin/owner only — commission is sensitive payroll
    /// data.
    /// </summary>
    [HttpPatch("session/{id}/commission-override")]
    [Authorize(Roles = "Admin,Manager")]
    public async Task<IActionResult> SetSessionCommissionOverride(string id, [FromBody] SessionCommissionOverrideRequest request)
    {
        if (request.Amount is < 0m)
            return BadRequest(new { message = "Commission override cannot be negative." });
        try
        {
            var success = await _schedulingService.SetSessionCommissionOverrideAsync(id, request.Amount);
            if (!success) return NotFound(new { message = "Session not found." });
            return Ok(new
            {
                message = request.Amount.HasValue ? "Commission override saved." : "Commission override cleared.",
                commissionOverride = request.Amount,
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    // ── V2: Calendar Operations ──────────────────────────────────────────

    /// <summary>
    /// Admin creates an ad-hoc (non-blueprint) session. Sets Origin = MANUAL.
    /// </summary>
    [HttpPost("session/manual")]
    [Authorize(Roles = "Admin,Manager,Receptionist,HeadInstructor")]
    public async Task<IActionResult> CreateManualSession([FromBody] CalendarSession session)
    {
        try
        {
            var created = await _schedulingService.CreateManualSessionAsync(session);
            return Ok(created);
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Override a materialised session: reschedule, swap instructor, change capacity.
    /// The original session is mutated in-place with IsOverride = true.
    /// </summary>
    [HttpPatch("session/{id}/override")]
    [Authorize(Roles = "Admin,Manager,Receptionist,HeadInstructor,Instructor")]
    public async Task<IActionResult> OverrideSession(string id, [FromBody] OverrideSessionRequest request)
    {
        // SPM-91 — resolve the public-visibility intent. When the request omits
        // IsPublic (legacy clients), preserve the session's current value rather
        // than defaulting it on or off.
        var current = await _schedulingService.GetSessionByIdAsync(id);
        if (current is null) return NotFound(new { message = "Session not found." });

        var updated = new CalendarSession
        {
            InstructorId = request.InstructorId,
            InstructorName = request.InstructorName,
            ClassName = request.ClassName,
            FocusArea = request.FocusArea,
            DifficultyLevel = request.DifficultyLevel,
            Capacity = request.Capacity,
            StartTime = request.StartTime,
            EndTime = request.EndTime,
            Status = request.Status,
            IsPublic = request.IsPublic ?? current.IsPublic,
        };
        var success = await _schedulingService.OverrideSessionAsync(id, updated, request.Note);
        if (!success) return NotFound(new { message = "Session not found." });
        return Ok(new { message = "Session overridden." });
    }

    /// <summary>
    /// Returns all sessions for a specific studio-local date. Used by the
    /// admin day-view calendar.
    /// </summary>
    [HttpGet("day/{date}")]
    [Authorize(Roles = "Admin,Manager,Receptionist,HeadInstructor,Instructor")]
    public async Task<IActionResult> GetDayView(DateTime date)
    {
        var sessions = await _schedulingService.GetSessionsByDateAsync(date);
        return Ok(sessions);
    }

    // ── V2: Freelance Operations ─────────────────────────────────────────

    /// <summary>
    /// Create a freelance rental session. Admin only.
    /// </summary>
    [HttpPost("session/freelance")]
    [Authorize(Roles = "Admin,Manager")]
    public async Task<IActionResult> CreateFreelanceSession([FromBody] CalendarSession session)
    {
        try
        {
            var created = await _schedulingService.CreateFreelanceSessionAsync(session);
            return Ok(created);
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Complete a freelance session and debit package credits.
    /// </summary>
    [HttpPost("session/{id}/complete-freelance")]
    [Authorize(Roles = "Admin,Manager")]
    public async Task<IActionResult> CompleteFreelanceSession(string id, [FromBody] FreelanceCompleteRequest request)
    {
        try
        {
            var result = await _schedulingService.CompleteFreelanceSessionAsync(id, request.Headcount);
            if (result == null) return NotFound(new { message = "Freelance session not found or not a freelance session." });
            return Ok(result);
        }
        catch (BusinessRuleException ex)
        {
            return BadRequest(new { message = ex.Message, code = ex.Code });
        }
    }
}

public class AddStudentRequest
{
    public string ClientId { get; set; } = null!;
    public string ClientName { get; set; } = null!;
    public string? ClientPhone { get; set; }
    public int Quantity { get; set; } = 1;
}

/// <summary>Request DTO for the inline attendee seat-quantity adjuster (card cmskphkyx…).</summary>
public class AdjustQuantityRequest
{
    /// <summary>The new total number of seats for this attendee (minimum 1).</summary>
    public int Quantity { get; set; } = 1;
}

/// <summary>Request DTO for splitting a multi-seat booking into individual bookings.</summary>
public class SplitBookingRequest
{
    /// <summary>The additional people (Quantity − 1 of them); the original booking keeps one seat.</summary>
    public List<SplitSeatDto> People { get; set; } = new();
}

/// <summary>SPM-79 — Request DTO for the admin reschedule of an existing booking.</summary>
public class AdminRescheduleBookingRequest
{
    /// <summary>The target session the booking should be moved to.</summary>
    public string NewSessionId { get; set; } = null!;
}

public class StatusUpdateRequest
{
    public string Status { get; set; } = null!;
}

/// <summary>SPM-70 — Request DTO for the "Block this class" toggle.</summary>
public class SessionBlockStatusRequest
{
    /// <summary>True to block the class (Status → BLOCKED); false to revert it.</summary>
    public bool Blocked { get; set; }
}

/// <summary>SPM — Request DTO for the per-class instructor commission override control.</summary>
public class SessionCommissionOverrideRequest
{
    /// <summary>
    /// Flat instructor commission (VND) for this class, or null to clear the
    /// override and revert to the computed rate/tier. Must be non-negative.
    /// </summary>
    public decimal? Amount { get; set; }
}

public class FlagUpdateRequest
{
    public bool IsFreeClass { get; set; }
    public bool CountsTowardsCommission { get; set; }
}

/// <summary>V2 — Request DTO for overriding a materialised session.</summary>
public class OverrideSessionRequest
{
    public string InstructorId { get; set; } = "";
    public string InstructorName { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string? FocusArea { get; set; }
    public string? DifficultyLevel { get; set; }
    public int Capacity { get; set; }
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public string? Note { get; set; }
    /// <summary>Optional status override (SCHEDULED, COMPLETED, NO_SHOW, CANCELLED).</summary>
    public string? Status { get; set; }
    /// <summary>
    /// SPM-91 — Optional per-session public-visibility override. When null the
    /// session's current IsPublic is preserved; when set it flips the session
    /// public/private. Defaults to true on the wire so legacy clients that omit
    /// the field keep sessions public.
    /// </summary>
    public bool? IsPublic { get; set; }
}

/// <summary>V2 — Request DTO for completing a freelance session.</summary>
public class FreelanceCompleteRequest
{
    public int Headcount { get; set; }
}

/// <summary>Request DTO for collecting a studio payment against a booking.</summary>
public class CollectBookingPaymentRequest
{
    public decimal Amount { get; set; }
    public string PaymentMethod { get; set; } = "CASH";
    public string? Notes { get; set; }
    /// <summary>Number of people who actually attended (≤ booked seats). Shrinks the
    /// booking and charges/deducts only for the attendees. Null = charge all seats.</summary>
    public int? AttendingSeats { get; set; }

    /// <summary>
    /// SPM — Optional discount applied at Collect time (front-desk manual price
    /// adjustment). <see cref="Amount"/> remains the NET amount actually
    /// collected/tendered; this is recorded separately so the resulting invoice
    /// carries a real TotalDiscount/LineDiscount (gross = Amount + DiscountAmount)
    /// instead of the discount silently vanishing with no audit trail — the bug
    /// behind SP-INV-260826-0002 and the earlier 2026-08-16 report.
    /// </summary>
    public decimal? DiscountAmount { get; set; }

    /// <summary>
    /// Optional split-tender lines. When supplied (≥1 line), the collected
    /// <see cref="Amount"/> is recorded as one Payment ledger row per line —
    /// validated to sum to <see cref="Amount"/> — so a single order paid across
    /// multiple methods credits each income stream its real share. Null/empty =
    /// the whole amount is recorded once via <see cref="PaymentMethod"/>.
    /// </summary>
    public List<PaymentSplitLine>? PaymentSplits { get; set; }
}

/// <summary>Request DTO for the atomic POS walk-in class checkout.</summary>
public class WalkInCheckoutRequest
{
    public string SessionId { get; set; } = null!;
    public string ClientId { get; set; } = null!;
    public decimal Amount { get; set; }
    public string PaymentMethod { get; set; } = "CASH";
    public string? Notes { get; set; }
    /// <summary>
    /// When PaymentMethod is PACKAGE_CREDIT, this identifies the wallet to debit.
    /// If null, the service auto-selects the best-fit active package for the session format.
    /// </summary>
    public string? PackageInstanceId { get; set; }

    /// <summary>
    /// Optional partner referral discount percentage (e.g. 0.10 = 10% off).
    /// When supplied, the instructor's commission is calculated against the
    /// net-of-discount class price rather than the full blueprint price.
    /// </summary>
    public decimal? ReferralDiscountPct { get; set; }
}
