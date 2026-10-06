using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Interfaces;
using SoulPilates.Services;
using System.Linq;

namespace SoulPilates.API.Controllers;

/// <summary>
/// P3-S09 — instructor self-service portal API.
///
/// <para>
/// Role-gated at the controller level: every endpoint here requires
/// a valid JWT with <c>Role = "Instructor"</c>. Admin / Owner users
/// hitting these endpoints will receive HTTP 403, even though their
/// tokens are otherwise valid for the platform.
/// </para>
///
/// <para>
/// <b>Admin impersonation</b>: Admin and SuperAdmin users may pass
/// <c>?viewAs={staffId}</c> on any endpoint to impersonate an
/// instructor. This is enforced server-side — Instructor-role tokens
/// always resolve their own <c>staff_id</c> JWT claim regardless of
/// the query parameter.
/// </para>
/// </summary>
[ApiController]
[Authorize(Roles = "Instructor,HeadInstructor,Admin,SuperAdmin,Owner")]
[Route("api/instructor")]
public class InstructorController : ControllerBase
{
    private readonly IInstructorService _instructorService;
    private readonly ISchedulingService _schedulingService;
    private readonly IClientService _clientService;
    private readonly IWaitlistService _waitlistService;

    public InstructorController(
        IInstructorService instructorService,
        ISchedulingService schedulingService,
        IClientService clientService,
        IWaitlistService waitlistService)
    {
        _instructorService = instructorService;
        _schedulingService = schedulingService;
        _clientService = clientService;
        _waitlistService = waitlistService;
    }

    /// <summary>
    /// SPM-83: instructor-scoped client search for the quick-add-booking UI.
    /// Returns a MINIMAL projection (id/name/phone/email) so instructors can pick an
    /// existing client to add to their own class WITHOUT exposing the internal notes /
    /// medical history that the admin-only GET /api/client list returns.
    /// </summary>
    [HttpGet("clients")]
    public async Task<IActionResult> SearchClients([FromQuery] string? search)
    {
        if (IsPlainInstructor())
        {
            // Regular instructors can't browse the client base: they must type at least 3 characters
            // of a NAME (phone / email fragments don't match, so this can't be used to probe contact
            // details) and get back at most 5 id + name pairs.
            var q = (search ?? "").Trim();
            if (q.Length < 3) return Ok(System.Array.Empty<object>());
            var byName = (await _clientService.SearchClientsAsync(q))
                .Where(c => (c.FullName ?? "").Contains(q, System.StringComparison.OrdinalIgnoreCase))
                .Take(5)
                .Select(c => new { id = c.Id, name = c.FullName });
            return Ok(byName);
        }

        var clients = await _clientService.SearchClientsAsync(search ?? "");
        var results = clients.Select(c => new { id = c.Id, name = c.FullName, phone = c.PhoneNumber, email = c.Email });
        return Ok(results);
    }

    /// <summary>
    /// Sentinel <c>viewAs</c> value (SPM-103) that requests the
    /// whole-studio "All instructors" aggregate view rather than a
    /// single impersonated instructor. Matched case-insensitively.
    /// </summary>
    private const string ViewAsAll = "all";

    /// <summary>
    /// Resolves the effective Staff ID for this request.
    ///
    /// <para>
    /// For Admin / SuperAdmin / Owner users: if a <c>viewAs</c> query
    /// parameter is present and non-empty, returns that value so the
    /// privileged user can impersonate any instructor. Otherwise falls
    /// back to their own JWT <c>staff_id</c> claim (which may be null
    /// for admin/owner-only users with no Staff link).
    /// </para>
    ///
    /// <para>
    /// For Instructor users: always returns their own JWT <c>staff_id</c>
    /// claim, ignoring <c>viewAs</c> entirely (defence-in-depth).
    /// </para>
    ///
    /// <para>
    /// SPM-103: the <c>viewAs=all</c> sentinel is NOT a staff id — it is
    /// handled separately by <see cref="IsAllInstructorsMode"/> on the
    /// schedule/calendar endpoints. This method returns null for it so
    /// any caller that does not opt into the aggregate view degrades to
    /// the "no staff linked" path rather than treating "all" as an id.
    /// </para>
    /// </summary>
    private string? ResolveStaffId()
    {
        var ownStaffId = User.FindFirst("staff_id")?.Value;
        var viewAs = HttpContext.Request.Query["viewAs"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(viewAs) && IsAdminRole())
        {
            if (string.Equals(viewAs, ViewAsAll, StringComparison.OrdinalIgnoreCase))
                return null;
            return viewAs;
        }
        return ownStaffId;
    }

    /// <summary>
    /// SPM-103 — true when a privileged user (Admin / SuperAdmin / Owner)
    /// has requested the whole-studio "All instructors" aggregate view
    /// via <c>?viewAs=all</c>. Instructor-role tokens can never enter
    /// this mode (the <c>viewAs</c> query param is ignored for them).
    /// </summary>
    private bool IsAllInstructorsMode()
    {
        if (!IsAdminRole())
            return false;
        var viewAs = HttpContext.Request.Query["viewAs"].FirstOrDefault();
        return string.Equals(viewAs, ViewAsAll, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns true when the authenticated user carries a privileged
    /// role that may impersonate instructors via <c>?viewAs</c>: Admin,
    /// SuperAdmin, or (SPM-103) Owner. Owners get the same schedule /
    /// roster impersonation parity as admins, but are still blocked from
    /// the earnings / financial endpoints (enforced per-endpoint).
    /// </summary>
    private bool IsAdminRole()
    {
        return User.IsInRole("Admin") || User.IsInRole("SuperAdmin") || User.IsInRole("Owner");
    }

    /// <summary>
    /// Head Instructor — a senior instructor who oversees the whole studio's
    /// schedule. Grants read access to EVERY instructor's classes (calendar +
    /// class detail), but NOT financial impersonation: earnings stay their own,
    /// so this is intentionally separate from <see cref="IsAdminRole"/>.
    /// </summary>
    private bool IsHeadInstructor() => User.IsInRole("HeadInstructor");

    /// <summary>
    /// True only for a regular Instructor (not Admin / Owner / SuperAdmin / Head Instructor). Plain
    /// instructors get a restricted view of client data: no phone / email, no package, payment or
    /// spend information, and only for clients booked into their own classes.
    /// </summary>
    private bool IsPlainInstructor() =>
        User.IsInRole("Instructor") && !IsAdminRole() && !IsHeadInstructor();

    /// <summary>
    /// Returns the redacted <c>InstructorProfileDto</c> for the
    /// authenticated user (or the impersonated instructor when
    /// <c>?viewAs={staffId}</c> is supplied by an admin).
    /// Returns 404 with <c>{ profileLinked = false }</c>
    /// when no staff row is found.
    /// </summary>
    [HttpGet("me")]
    public async Task<IActionResult> GetMe()
    {
        var staffId = ResolveStaffId();
        var profile = await _instructorService.GetProfileAsync(staffId);
        if (profile == null)
            return NotFound(new { profileLinked = false });
        return Ok(profile);
    }

    /// <summary>
    /// P3-S10 — upcoming-class schedule for the instructor.
    /// Supports <c>?viewAs={staffId}</c> for admin impersonation.
    ///
    /// <para>
    /// SPM-103 note: the whole-studio "All instructors" aggregate is
    /// served by the <c>calendar</c> endpoint (which the dashboard
    /// schedule/roster view consumes). This endpoint returns a roster-
    /// enriched DTO assembled by <see cref="IInstructorService"/>, which
    /// is single-instructor by contract; an aggregate variant would
    /// require an <c>IInstructorService</c> change outside this slice's
    /// file scope, so <c>?viewAs=all</c> is intentionally NOT wired here.
    /// </para>
    /// </summary>
    [HttpGet("schedule")]
    public async Task<IActionResult> GetSchedule()
    {
        var staffId = ResolveStaffId();
        if (string.IsNullOrWhiteSpace(staffId))
            return NotFound(new { profileLinked = false });
        var schedule = await _instructorService.GetUpcomingScheduleAsync(staffId);
        return Ok(schedule);
    }

    /// <summary>
    /// Instructor-safe booking list for the portal. Instructors are scoped to
    /// their own sessions; privileged users may impersonate or use viewAs=all.
    /// </summary>
    [HttpGet("bookings")]
    public async Task<IActionResult> GetBookings([FromQuery] BookingListQuery query)
    {
        if (!IsAllInstructorsMode())
        {
            var staffId = ResolveStaffId();
            if (string.IsNullOrWhiteSpace(staffId))
                return NotFound(new { profileLinked = false });
            query.InstructorId = staffId;
        }

        var result = await _schedulingService.ListBookingsAsync(query);
        if (IsPlainInstructor())
            foreach (var b in result.Items) InstructorClientRedaction.Apply(b);
        return Ok(result);
    }

    /// <summary>
    /// Instructor-safe class detail used by the schedule drawer.
    /// </summary>
    [HttpGet("class/{sessionId}")]
    public async Task<IActionResult> GetClassDetail(string sessionId)
    {
        var detail = await _schedulingService.GetClassDetailAsync(sessionId);
        if (detail is null)
            return NotFound(new { message = "Class session not found." });

        if (!IsAdminRole() && !IsHeadInstructor())
        {
            var staffId = ResolveStaffId();
            if (string.IsNullOrWhiteSpace(staffId))
                return NotFound(new { profileLinked = false });
            if (!string.Equals(detail.InstructorId, staffId, System.StringComparison.Ordinal))
                return StatusCode(403, new { message = "You can only view your own class details." });
        }

        if (IsPlainInstructor()) InstructorClientRedaction.Apply(detail);
        return Ok(detail);
    }

    /// <summary>
    /// Instructor-safe waitlist read for the schedule drawer.
    /// </summary>
    [HttpGet("session/{sessionId}/waitlist")]
    public async Task<IActionResult> GetSessionWaitlist(string sessionId)
    {
        var session = await _schedulingService.GetSessionByIdAsync(sessionId);
        if (session == null)
            return NotFound(new { message = "Session not found." });

        if (!IsAdminRole() && !IsHeadInstructor())
        {
            var staffId = ResolveStaffId();
            if (string.IsNullOrWhiteSpace(staffId))
                return NotFound(new { profileLinked = false });
            if (!string.Equals(session.InstructorId, staffId, System.StringComparison.Ordinal))
                return StatusCode(403, new { message = "You can only view the waitlist for your own sessions." });
        }

        var entries = await _waitlistService.GetActiveForSessionAsync(sessionId);
        var hideContact = IsPlainInstructor();
        return Ok(entries.Select((e, i) => new
        {
            entryId = e.Id,
            position = i + 1,
            clientId = e.ClientId,
            clientName = e.ClientName,
            clientPhone = hideContact ? null : e.ClientPhone,
            clientEmail = hideContact ? null : e.ClientEmail,
            joinedAt = e.JoinedAt,
        }));
    }

    /// <summary>
    /// P3-S10 — current-month earnings for the instructor.
    /// Live recalc — does not write a <see cref="SoulPilates.Core.Entities.PayrollRun"/>.
    /// Supports <c>?viewAs={staffId}</c> for admin impersonation.
    ///
    /// <para>
    /// SPM-103: the Owner role is deliberately NOT granted instructor
    /// earnings / financial visibility. Owners are allowed onto this
    /// controller only for the schedule / roster impersonation parity,
    /// so this endpoint explicitly rejects Owner-only tokens with 403.
    /// Admin / SuperAdmin retain their existing access; instructors keep
    /// their own earnings.
    /// </para>
    /// </summary>
    [HttpGet("earnings")]
    public async Task<IActionResult> GetEarnings([FromQuery] int? year = null, [FromQuery] int? month = null)
    {
        // SPM-103 — financial endpoints stay off-limits to Owner. An
        // Owner that does not also hold Admin/SuperAdmin/Instructor is
        // blocked here even though the controller-level [Authorize]
        // admits the role for schedule/roster.
        if (User.IsInRole("Owner")
            && !User.IsInRole("Admin")
            && !User.IsInRole("SuperAdmin")
            && !User.IsInRole("Instructor"))
            return StatusCode(403, new { message = "Owners do not have access to instructor earnings." });

        var staffId = ResolveStaffId();
        var earnings = await _instructorService.GetCurrentMonthEarningsAsync(staffId, year, month);
        if (earnings is null)
            return NotFound(new { profileLinked = false });
        return Ok(earnings);
    }

    /// <summary>
    /// Per-day counts of the instructor's taught classes for a given month
    /// (studio-local). Returns the effective year/month, a day→count map and the total.
    /// </summary>
    [HttpGet("class-days")]
    public async Task<IActionResult> GetClassDays([FromQuery] int? year = null, [FromQuery] int? month = null)
    {
        var staffId = ResolveStaffId();
        if (string.IsNullOrWhiteSpace(staffId))
            return NotFound(new { profileLinked = false });

        var nowLocal = DateTime.UtcNow + TimeSpan.FromHours(7);
        var y = year ?? nowLocal.Year;
        var mo = month ?? nowLocal.Month;

        var counts = await _instructorService.GetClassDaysAsync(staffId, y, mo);
        return Ok(new
        {
            year = y,
            month = mo,
            total = counts.Values.Sum(),
            counts = counts.ToDictionary(k => k.Key.ToString(), v => v.Value),
        });
    }

    // ── V2: Calendar Operations for Instructors ──────────────────────────

    /// <summary>
    /// V2 — Instructor creates a manual (ad-hoc) session on their own schedule.
    /// Supports <c>?viewAs={staffId}</c> for admin impersonation.
    /// </summary>
    [HttpPost("session/manual")]
    public async Task<IActionResult> CreateManualSession([FromBody] SoulPilates.Core.Entities.CalendarSession session)
    {
        var staffId = ResolveStaffId();
        if (string.IsNullOrWhiteSpace(staffId))
            return NotFound(new { profileLinked = false });

        // Force instructor ownership
        session.InstructorId = staffId;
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
    /// V2 — Week-view sessions for the instructor's calendar.
    /// Returns sessions in a date range, scoped to the resolved instructor.
    /// Supports <c>?viewAs={staffId}</c> for admin impersonation.
    ///
    /// <para>
    /// SPM-103: when a privileged user (Admin / SuperAdmin / Owner)
    /// passes <c>?viewAs=all</c>, this returns the whole-studio session
    /// set for the range WITHOUT filtering to a single instructor — the
    /// aggregate schedule/roster the owner uses to "see everyone's
    /// classes". This is schedule/roster data only; no earnings or
    /// financial figures are added here.
    /// </para>
    /// </summary>
    [HttpGet("calendar")]
    public async Task<IActionResult> GetCalendarSessions([FromQuery] DateTime start, [FromQuery] DateTime end)
    {
        var allSessions = await _schedulingService.GetSessionsAsync(start, end);

        // SPM-103 — "All instructors" aggregate: return every
        // instructor's sessions, unfiltered. Head Instructors always see the
        // whole studio's schedule on their own portal.
        if (IsAllInstructorsMode() || IsHeadInstructor())
            return Ok(allSessions);

        var staffId = ResolveStaffId();
        if (string.IsNullOrWhiteSpace(staffId))
            return NotFound(new { profileLinked = false });

        var mySessions = allSessions.Where(s => s.InstructorId == staffId);
        return Ok(mySessions);
    }

    /// <summary>
    /// V2 — Cancel a session. Admin impersonation skips ownership check.
    /// Instructors can only cancel their own sessions.
    /// </summary>
    [HttpDelete("session/{id}")]
    public async Task<IActionResult> CancelMySession(string id)
    {
        var staffId = ResolveStaffId();
        if (string.IsNullOrWhiteSpace(staffId))
            return NotFound(new { profileLinked = false });

        // Ownership check (admins impersonating bypass this)
        var session = await _schedulingService.GetSessionByIdAsync(id);
        if (session == null)
            return NotFound(new { message = "Session not found." });
        if (!IsAdminRole() && session.InstructorId != staffId)
            return StatusCode(403, new { message = "You can only cancel your own sessions." });

        var success = await _schedulingService.CancelSessionAsync(id);
        if (!success)
            return NotFound(new { message = "Session not found." });
        return Ok(new { message = "Session cancelled successfully." });
    }

    /// <summary>
    /// Instructor blocks / unblocks one of their OWN classes from the PWA. Flips
    /// the session Status to BLOCKED (hidden from the public booking page, refuses
    /// reservations) and back, without deleting it — existing bookings are left
    /// untouched. Ownership-checked; admins impersonating bypass.
    /// </summary>
    [HttpPatch("session/{id}/block-status")]
    public async Task<IActionResult> SetMySessionBlockStatus(string id, [FromBody] InstructorBlockStatusRequest request)
    {
        var staffId = ResolveStaffId();
        if (string.IsNullOrWhiteSpace(staffId))
            return NotFound(new { profileLinked = false });

        var session = await _schedulingService.GetSessionByIdAsync(id);
        if (session == null)
            return NotFound(new { message = "Session not found." });
        if (!IsAdminRole() && session.InstructorId != staffId)
            return StatusCode(403, new { message = "You can only manage your own classes." });

        var success = await _schedulingService.SetSessionBlockedAsync(id, request.Blocked);
        if (!success)
            return NotFound(new { message = "Session not found or already in the requested state." });
        return Ok(new { message = request.Blocked ? "Class blocked." : "Class unblocked." });
    }

    /// <summary>
    /// V2 — Instructor reschedules one of their own sessions (time change).
    /// Only allows modifying start/end time and capacity. Admin impersonation
    /// skips ownership check.
    /// </summary>
    [HttpPatch("session/{id}/reschedule")]
    public async Task<IActionResult> RescheduleMySession(string id, [FromBody] InstructorRescheduleRequest request)
    {
        var staffId = ResolveStaffId();
        if (string.IsNullOrWhiteSpace(staffId))
            return NotFound(new { profileLinked = false });

        // Ownership check (admins impersonating bypass this)
        var session = await _schedulingService.GetSessionByIdAsync(id);
        if (session == null)
            return NotFound(new { message = "Session not found." });
        if (!IsAdminRole() && session.InstructorId != staffId)
            return StatusCode(403, new { message = "You can only reschedule your own sessions." });

        var updated = new SoulPilates.Core.Entities.CalendarSession
        {
            InstructorId = staffId,
            InstructorName = session.InstructorName,
            ClassName = session.ClassName,
            FocusArea = session.FocusArea,
            DifficultyLevel = session.DifficultyLevel,
            Capacity = request.Capacity ?? session.Capacity,
            StartTime = request.StartTime,
            EndTime = request.EndTime,
        };
        var success = await _schedulingService.OverrideSessionAsync(id, updated, request.Note ?? "Rescheduled by instructor");
        if (!success)
            return NotFound(new { message = "Session not found." });
        return Ok(new { message = "Session rescheduled successfully." });
    }

    /// <summary>
    /// SPM-83 — Instructor quick-add: add an EXISTING client to a session,
    /// always UNPAID. Reuses the same service mechanics as the admin add-student
    /// flow (creates a BOOKED, WALK_IN attendance with no payment / invoice /
    /// credit deduction). Admin impersonation skips the ownership check.
    /// <para>
    /// A plain Instructor may only add to sessions they personally teach. A
    /// HeadInstructor — who "oversees the whole studio's schedule" per
    /// <see cref="IsHeadInstructor"/> and already has unrestricted roster access
    /// via the admin calendar (SchedulingController grants Admin/Receptionist/
    /// HeadInstructor equally there) — is exempt from the ownership check too,
    /// so front-desk-style attendee adds work the same way from the instructor
    /// portal as they do from the admin roster.
    /// </para>
    /// </summary>
    [HttpPost("session/{id}/add-student")]
    public async Task<IActionResult> AddStudentToMySession(string id, [FromBody] InstructorAddStudentRequest request)
    {
        var staffId = ResolveStaffId();
        if (string.IsNullOrWhiteSpace(staffId))
            return NotFound(new { profileLinked = false });

        // Ownership check (admins impersonating, and HeadInstructors, bypass this)
        var session = await _schedulingService.GetSessionByIdAsync(id);
        if (session == null)
            return NotFound(new { message = "Session not found." });
        if (!IsAdminRole() && !IsHeadInstructor() && session.InstructorId != staffId)
            return StatusCode(403, new { message = "You can only add clients to your own sessions." });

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
    /// Remove an attendee from a session. Ownership-checked: the session must be
    /// taught by the caller, and the booking must genuinely be on that session's
    /// roster. Frees the seat / refunds credit. Admins impersonating and
    /// HeadInstructors (whole-studio roster oversight, same as
    /// <see cref="AddStudentToMySession"/>) bypass the ownership check.
    /// </summary>
    [HttpDelete("session/{sessionId}/booking/{attendanceId}")]
    public async Task<IActionResult> RemoveMyAttendee(string sessionId, string attendanceId)
    {
        var staffId = ResolveStaffId();
        if (string.IsNullOrWhiteSpace(staffId))
            return NotFound(new { profileLinked = false });

        var session = await _schedulingService.GetSessionByIdAsync(sessionId);
        if (session == null)
            return NotFound(new { message = "Session not found." });
        if (!IsAdminRole() && !IsHeadInstructor() && session.InstructorId != staffId)
            return StatusCode(403, new { message = "You can only manage your own sessions." });

        var ok = await _schedulingService.RemoveAttendanceFromSessionAsync(sessionId, attendanceId);
        if (!ok) return NotFound(new { message = "Attendee not found on this class." });
        return Ok(new { message = "Attendee removed from class." });
    }

    /// <summary>
    /// Read-only, instructor-safe client profile (contact / health / visit history,
    /// NO financial data) shown when the instructor taps an attendee.
    /// </summary>
    [HttpGet("attendee/{clientId}/profile")]
    public async Task<IActionResult> GetAttendeeProfile(string clientId)
    {
        if (IsPlainInstructor())
        {
            // A regular instructor may only open the profile of a client who is booked into one of
            // their OWN classes, and gets the restricted projection (no contact / referral / tags).
            var staffId = ResolveStaffId();
            if (string.IsNullOrWhiteSpace(staffId))
                return NotFound(new { profileLinked = false });
            if (!await _schedulingService.HasClientBookedInstructorAsync(staffId, clientId))
                return StatusCode(403, new { message = "You can only view clients booked into your own classes." });
        }

        var profile = await _schedulingService.GetAttendeeProfileAsync(clientId);
        if (profile == null) return NotFound(new { message = "Client not found." });
        if (IsPlainInstructor()) profile = InstructorClientRedaction.Apply(profile);
        return Ok(profile);
    }

    /// <summary>
    /// SPM-79 — Instructor reschedules a BOOKED attendee off one of their OWN
    /// sessions onto a different (future) session. Reuses the same service
    /// mechanics as the admin reschedule (<see cref="ISchedulingService.AdminRescheduleBookingAsync"/>,
    /// which carries over the original payment/credit, adjusts both sessions'
    /// CurrentBookings, promotes the old session's waitlist and emails the
    /// customer) WITHOUT any payment requirement — an UNPAID booking can be moved.
    ///
    /// <para>
    /// Ownership: the attendance's CURRENT session (<paramref name="request"/>.CurrentSessionId)
    /// must be taught by the caller (admins / owners impersonating skip the check),
    /// and the supplied <c>attendanceId</c> must genuinely be on that session's
    /// roster — this prevents an instructor moving an arbitrary booking by naming a
    /// session they happen to own. All remaining business rules (booking is BOOKED,
    /// not already rescheduled, target session exists / has capacity / is in the
    /// future / shares the same format) are enforced inside the service.
    /// </para>
    /// </summary>
    [HttpPost("booking/{attendanceId}/reschedule")]
    public async Task<IActionResult> RescheduleMyBooking(string attendanceId, [FromBody] InstructorRescheduleBookingRequest request)
    {
        var staffId = ResolveStaffId();
        if (string.IsNullOrWhiteSpace(staffId))
            return NotFound(new { profileLinked = false });

        if (request is null
            || string.IsNullOrWhiteSpace(request.CurrentSessionId)
            || string.IsNullOrWhiteSpace(request.NewSessionId))
            return BadRequest(new { message = "Both the current session and a target session are required." });

        // Resolve the attendance's CURRENT session and confirm the caller teaches
        // it (admins / owners impersonating bypass the ownership check). Using the
        // class-detail projection lets us also verify the attendance is actually on
        // this session's roster before moving it.
        var currentDetail = await _schedulingService.GetClassDetailAsync(request.CurrentSessionId);
        if (currentDetail == null)
            return NotFound(new { message = "Session not found." });
        if (!IsAdminRole() && currentDetail.InstructorId != staffId)
            return StatusCode(403, new { message = "You can only reschedule bookings on your own sessions." });
        if (!currentDetail.Attendees.Any(a => a.AttendanceId == attendanceId))
            return BadRequest(new { message = "That booking is not on the selected session." });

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
    /// SPM-106 — Instructor transfers one of their own UPCOMING sessions to
    /// another instructor. Mirrors the admin instructor-swap (OverrideSessionAsync,
    /// which also notifies the newly-assigned instructor via
    /// NotifyInstructorReassignedIfChanged), but is scoped so an instructor may
    /// only hand off a session they currently teach.
    ///
    /// <para>
    /// Guards: the session must belong to the caller (admins impersonating skip
    /// the ownership check) AND be genuinely upcoming — Status == SCHEDULED and
    /// StartTime in the future. Completed / in-progress / cancelled / blocked
    /// sessions are rejected. The new instructor must be a different, active
    /// staff member; their name / photo are resolved from Staff when the caller
    /// does not supply them.
    /// </para>
    /// </summary>
    [HttpPost("session/{id}/transfer")]
    public async Task<IActionResult> TransferMySession(string id, [FromBody] InstructorTransferRequest request)
    {
        var staffId = ResolveStaffId();
        if (string.IsNullOrWhiteSpace(staffId))
            return NotFound(new { profileLinked = false });

        if (request is null || string.IsNullOrWhiteSpace(request.NewInstructorId))
            return BadRequest(new { message = "A target instructor is required." });

        var session = await _schedulingService.GetSessionByIdAsync(id);
        if (session == null)
            return NotFound(new { message = "Session not found." });

        // Ownership check (admins impersonating bypass this).
        if (!IsAdminRole() && session.InstructorId != staffId)
            return StatusCode(403, new { message = "You can only transfer your own sessions." });

        // Must be a genuinely upcoming, scheduled class — not completed,
        // in-progress, cancelled or blocked.
        if (!string.Equals(session.Status, "SCHEDULED", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Only upcoming scheduled sessions can be transferred." });
        if (session.StartTime <= DateTime.UtcNow)
            return BadRequest(new { message = "Only sessions that have not yet started can be transferred." });

        // No-op transfer to the same instructor is rejected so the reassignment
        // notification (and OVERRIDE flag) only fires on a real hand-off.
        if (string.Equals(session.InstructorId, request.NewInstructorId, StringComparison.Ordinal))
            return BadRequest(new { message = "The session is already assigned to that instructor." });

        // Resolve the target instructor's display name / photo from Staff when the
        // caller did not supply them. Also validates the target exists and is active.
        var target = await _schedulingService.GetInstructorByIdAsync(request.NewInstructorId);
        if (target is null || !target.IsActive)
            return BadRequest(new { message = "Target instructor not found or inactive." });

        var newName = !string.IsNullOrWhiteSpace(request.NewInstructorName)
            ? request.NewInstructorName!.Trim()
            : target.Name;

        // Carry over the session's current details unchanged; only the instructor
        // assignment moves. IsPublic is preserved (OverrideSessionAsync always
        // writes it, so we echo the current value rather than defaulting it).
        var updated = new SoulPilates.Core.Entities.CalendarSession
        {
            InstructorId = request.NewInstructorId,
            InstructorName = newName,
            InstructorPhotoUrl = target.PhotoUrl,
            ClassName = session.ClassName,
            FocusArea = session.FocusArea,
            DifficultyLevel = session.DifficultyLevel,
            Capacity = session.Capacity,
            StartTime = session.StartTime,
            EndTime = session.EndTime,
            Status = session.Status,
            IsPublic = session.IsPublic,
        };

        var note = !string.IsNullOrWhiteSpace(request.Note)
            ? request.Note!.Trim()
            : "Transferred by instructor";
        var success = await _schedulingService.OverrideSessionAsync(id, updated, note);
        if (!success)
            return NotFound(new { message = "Session not found." });
        return Ok(new { message = "Session transferred successfully.", newInstructorId = request.NewInstructorId, newInstructorName = newName });
    }
}

/// <summary>Request DTO for instructor self-service reschedule.</summary>
public class InstructorBlockStatusRequest
{
    public bool Blocked { get; set; }
}

public class InstructorRescheduleRequest
{
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public int? Capacity { get; set; }
    public string? Note { get; set; }
}

/// <summary>
/// SPM-79 — Request DTO for an instructor rescheduling one of their booked
/// attendees onto a different session. <see cref="CurrentSessionId"/> is the
/// session the booking is currently on (used for the ownership / roster check);
/// <see cref="NewSessionId"/> is the target session to move it to.
/// </summary>
public class InstructorRescheduleBookingRequest
{
    /// <summary>The session the booking currently sits on (must be taught by the caller).</summary>
    public string CurrentSessionId { get; set; } = null!;

    /// <summary>The target session the booking should be moved to.</summary>
    public string NewSessionId { get; set; } = null!;
}

/// <summary>SPM-83 — Request DTO for the instructor quick-add (existing client, unpaid).</summary>
public class InstructorAddStudentRequest
{
    public string ClientId { get; set; } = null!;
    public string ClientName { get; set; } = null!;
    public string? ClientPhone { get; set; }
    public int Quantity { get; set; } = 1;
}

/// <summary>SPM-106 — Request DTO for an instructor transferring an upcoming session to another instructor.</summary>
public class InstructorTransferRequest
{
    /// <summary>Staff id of the instructor the session is being handed off to.</summary>
    public string NewInstructorId { get; set; } = null!;

    /// <summary>Optional display name override; resolved from Staff when omitted.</summary>
    public string? NewInstructorName { get; set; }

    /// <summary>Optional note recorded as the session's override note.</summary>
    public string? Note { get; set; }
}
