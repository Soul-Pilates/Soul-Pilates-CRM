using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Exceptions;
using SoulPilates.Core.Interfaces;
using SoulPilates.Core.Notifications;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace SoulPilates.API.Controllers;

[ApiController]
[Route("api/[controller]")]
// NOTE: auth is per-action. Public booking-funnel endpoints are marked
// [AllowAnonymous] individually; the protected ones carry [Authorize]. A
// class-level [AllowAnonymous] used to sit here and silently overrode every
// method-level [Authorize] (ASP0026), exposing the Admin waitlist PII endpoint.
public class BookingController : ControllerBase
{
    private readonly ISchedulingService _schedulingService;
    private readonly IClientService _clientService;
    private readonly IWalletService _walletService;
    // P4-S02 — Waitlist surface for the customer portal + admin visibility.
    private readonly IWaitlistService _waitlistService;
    private readonly ICustomerAuthService _customerAuth;

    public BookingController(
        ISchedulingService schedulingService,
        IClientService clientService,
        IWalletService walletService,
        IWaitlistService waitlistService,
        ICustomerAuthService customerAuth)
    {
        _schedulingService = schedulingService;
        _clientService = clientService;
        _walletService = walletService;
        _waitlistService = waitlistService;
        _customerAuth = customerAuth;
    }

    /// <summary>
    /// Public schedule — returns available classes with rich display data.
    /// No auth required.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("schedule")]
    public async Task<IActionResult> GetPublicSchedule([FromQuery] DateTime start, [FromQuery] DateTime end, [FromQuery] string? format, [FromQuery] string? instructorId)
    {
        var sessions = await _schedulingService.GetPublicScheduleAsync(start, end, format, instructorId);
        var result = sessions.Select(s => new
        {
            s.Id,
            s.ClassBlueprintId,
            s.InstructorId,
            s.ClassName,
            s.FocusArea,
            s.DifficultyLevel,
            s.Format,
            s.InstructorName,
            s.InstructorPhotoUrl,
            s.StartTime,
            s.EndTime,
            s.Capacity,
            s.CurrentBookings,
            // SPM-71 — keep returning the singular for back-compat AND the full
            // list so the booking page can show/filter on multiple equipment.
            // Old sessions only have the singular: treat a missing list as [singular].
            s.EquipmentType,
            EquipmentTypes = ResolveEquipmentTypes(s),
            s.ImageUrl,
            s.Tags,
            SpotsLeft = s.Capacity - s.CurrentBookings,
            IsFull = s.CurrentBookings >= s.Capacity
        });
        return Ok(result);
    }

    /// <summary>
    /// Get full class details for the offcanvas / detail view.
    /// Combines CalendarSession + ClassBlueprint + Staff data.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("class/{sessionId}")]
    public async Task<IActionResult> GetClassDetails(string sessionId)
    {
        var session = await _schedulingService.GetSessionByIdAsync(sessionId);
        // SPM-91: hide private (non-public) sessions from the public booking detail endpoint.
        // Booking is already blocked in ReserveSpotAsync; this closes the read-only detail disclosure.
        // Admin/instructor/payment paths call GetSessionByIdAsync directly and still see private sessions.
        if (session == null || !session.IsPublic) return NotFound(new { message = "Session not found." });

        // Pull rich blueprint data (description, benefits, muscle areas, etc.)
        var blueprint = await _schedulingService.GetBlueprintByIdAsync(session.ClassBlueprintId);
        var instructor = await _schedulingService.GetInstructorByIdAsync(session.InstructorId);

        return Ok(new
        {
            session = new
            {
                session.Id,
                session.ClassName,
                session.FocusArea,
                session.DifficultyLevel,
                session.Format,
                session.StartTime,
                session.EndTime,
                session.Capacity,
                session.CurrentBookings,
                // SPM-71 — singular kept for back-compat; list lets the detail
                // view render every piece of equipment used by the class.
                session.EquipmentType,
                EquipmentTypes = ResolveEquipmentTypes(session),
                session.ImageUrl,
                session.Tags,
                session.DropInPrice,
                SpotsLeft = session.Capacity - session.CurrentBookings,
                IsFull = session.CurrentBookings >= session.Capacity,
                DurationMinutes = (int)(session.EndTime - session.StartTime).TotalMinutes
            },
            blueprint = blueprint == null ? null : new
            {
                blueprint.Description,
                blueprint.Benefits,
                blueprint.GoodFor,
                blueprint.MuscleAreas,
                blueprint.Tags,
                blueprint.EquipmentType,
                blueprint.ImageUrl,
                blueprint.DurationMinutes
            },
            instructor = instructor == null ? null : new
            {
                instructor.Id,
                instructor.Name,
                instructor.Bio,
                instructor.PhotoUrl,
                instructor.YearsExperience,
                instructor.Specialties
            }
        });
    }

    /// <summary>
    /// Get list of all active instructors for the private class flow.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("instructors")]
    public async Task<IActionResult> GetInstructors()
    {
        var instructors = await _schedulingService.GetActiveInstructorsAsync();
        return Ok(instructors.Select(i => new
        {
            i.Id,
            i.Name,
            i.Bio,
            i.PhotoUrl,
            i.YearsExperience,
            i.Specialties
        }));
    }

    /// <summary>
    /// P3-S11 — single-instructor public lookup for the public profile page.
    /// Mirrors the redacted projection of the list endpoint exactly — never
    /// serialise the raw <see cref="Staff"/> entity. P3-R3 mitigation.
    /// Returns 404 for missing or inactive instructors.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("instructors/{id}")]
    public async Task<IActionResult> GetInstructor(string id)
    {
        var instructor = await _schedulingService.GetInstructorByIdAsync(id);
        if (instructor is null || !instructor.IsActive)
            return NotFound(new { message = "Instructor not found." });

        return Ok(new
        {
            instructor.Id,
            instructor.Name,
            instructor.Bio,
            instructor.PhotoUrl,
            instructor.YearsExperience,
            instructor.Specialties
        });
    }

    /// <summary>
    /// Get list of available equipment types for the private class flow.
    /// Returns a static catalog with descriptions — admin can extend later.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("equipment")]
    public IActionResult GetEquipment()
    {
        var equipment = new[]
        {
            new {
                Id = "REFORMER",
                Name = "Reformer",
                Description = "A versatile bed-like frame with a sliding carriage, springs, and straps. Ideal for full-body resistance training and rehabilitation.",
                ImageUrl = "/assets/equipment/reformer.jpg",
                Benefits = new[] { "Full-body strength", "Improved posture", "Low-impact training" }
            },
            new {
                Id = "WUNDA_CHAIR",
                Name = "Wunda Chair",
                Description = "A compact piece focusing on core stability, balance, and lower-body strength through pedal-based exercises.",
                ImageUrl = "/assets/equipment/wunda-chair.jpg",
                Benefits = new[] { "Core stability", "Balance", "Functional strength" }
            },
            new {
                Id = "LADDER_BARREL",
                Name = "Ladder Barrel",
                Description = "A curved barrel with a ladder for stretching, spinal articulation, and advanced flexibility work.",
                ImageUrl = "/assets/equipment/ladder-barrel.jpg",
                Benefits = new[] { "Flexibility", "Spinal mobility", "Deep stretching" }
            }
        };
        return Ok(equipment);
    }

    /// <summary>
    /// Identity matching — looks up client by phone/email and returns active packages.
    /// No auth required. This is the "no-login magic".
    /// </summary>
    [AllowAnonymous]
    [HttpPost("identify")]
    public async Task<IActionResult> IdentifyClient([FromBody] IdentifyRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Phone) && string.IsNullOrWhiteSpace(request.Email))
            return BadRequest(new { message = "Phone or email is required." });

        var client = await _clientService.FindByPhoneOrEmailAsync(request.Phone ?? "", request.Email);
        if (client == null)
        {
            return Ok(new { matched = false });
        }

        // Get active packages for every format — DUO included, or a guest with a
        // Duo Private package would never see it here either (same gap fixed in
        // GetClientContext).
        var groupPkgs = await _walletService.GetActivePackagesForClientAsync(client.Id!, "GROUP");
        var privatePkgs = await _walletService.GetActivePackagesForClientAsync(client.Id!, "PRIVATE");
        var duoPkgs = await _walletService.GetActivePackagesForClientAsync(client.Id!, "DUO");
        var allActive = groupPkgs.Concat(privatePkgs).Concat(duoPkgs);

        return Ok(new
        {
            matched = true,
            clientId = client.Id,
            clientName = client.FullName,
            packages = allActive.Select(p => new
            {
                p.Id,
                p.Format,
                p.TotalCredits,
                p.CreditsRemaining,
                p.ExpiryDate,
                p.Status
            })
        });
    }

    /// <summary>
    /// Reserve a spot — creates RESERVED attendance without deducting credits.
    /// Credit deduction only happens on admin check-in.
    /// </summary>
    [AllowAnonymous]
    [HttpPost("reserve")]
    public async Task<IActionResult> ReserveSpot([FromBody] ReserveRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.SessionId))
            return BadRequest(new { message = "SessionId is required." });
        if (string.IsNullOrWhiteSpace(request.Name))
            return BadRequest(new { message = "Name is required." });
        if (string.IsNullOrWhiteSpace(request.Phone))
            return BadRequest(new { message = "Phone number is required." });

        // Guest guard: if this email/phone already belongs to a registered account,
        // steer the guest to log in instead of booking anonymously (prevents a
        // duplicate account and keeps the booking on the right profile). Skipped for
        // authenticated requests — a logged-in customer legitimately books with their
        // own contact details (which would otherwise match their own account).
        if (User?.Identity?.IsAuthenticated != true)
        {
            var match = await _customerAuth.MatchExistingAccountAsync(request.Email, request.Phone);
            if (match != null)
            {
                return Conflict(new
                {
                    requiresLogin = true,
                    matchedBy = match,
                    message = match == "email"
                        ? "You already have an account with this email. Please log in to book."
                        : "You already have an account with this phone number. Please log in to book."
                });
            }
        }

        // A signed-in customer always books against their own CRM profile.
        var clientId = User?.IsInRole("Customer") == true ? User.FindFirstValue("clientId") : null;
        if (string.IsNullOrWhiteSpace(clientId))
        {
            var client = await _clientService.FindByPhoneOrEmailAsync(request.Phone, request.Email)
                ?? await _clientService.CreateClientAsync(new Client
                {
                    FullName = request.Name, PhoneNumber = request.Phone, Email = request.Email,
                    ContactPlatform = "NONE", CountryOfOrigin = "Vietnam"
                });
            clientId = client.Id!;
        }

        // Find matching active package for the session format
        var session = await _schedulingService.GetSessionByIdAsync(request.SessionId);
        if (session == null) return NotFound(new { message = "Session not found." });

        string? packageId = null;
        if (!string.IsNullOrWhiteSpace(request.PackageId))
        {
            packageId = request.PackageId;
        }
        else
        {
            // Auto-match: find an active package matching the session format. Duo
            // Private bookings (PRIVATE session, 2 seats) must resolve the DUO
            // bucket first — the same preference WalletService applies at actual
            // checkout — or a customer holding only a Duo package would never be
            // shown "you have a package for this" at all.
            var (creditFormat, _) = await _walletService.ResolveBookingCreditBucketAsync(
                clientId, session.Format, request.Quantity);
            var packages = await _walletService.GetActivePackagesForClientAsync(clientId, creditFormat);
            packageId = packages.FirstOrDefault()?.Id;
        }

        try
        {
            var attendance = await _schedulingService.ReserveSpotAsync(
                request.SessionId, clientId, request.Name, request.Phone, request.Email, packageId,
                request.Goals, request.EquipmentType,
                quantity: request.Quantity,
                marketingSource: request.MarketingSource,
                marketingDetail: request.MarketingDetail,
                promoCode: request.PromoCode,
                offerType: request.OfferType);

            // ── No email / push here ──
            // The attendance is still RESERVED at this point — the customer
            // hasn't picked a payment method or paid. Sending a "Booking
            // Confirmed" email now would mislead customers who later abandon
            // checkout or whose Stripe payment fails.
            //
            // PaymentService is the single source of truth for the
            // RESERVED → BOOKED transition and owns BOTH the push fan-out
            // AND the confirmation email:
            //   • CreateIntentAsync   — zero-amount flows (PACKAGE_CREDIT,
            //                           PAY_AT_STUDIO) confirm immediately
            //   • MarkSucceededAsync  — Stripe success path

            return Ok(new
            {
                success = true,
                attendanceId = attendance.Id,
                guestToken = User?.Identity?.IsAuthenticated == true ? null : attendance.GuestCheckoutToken,
                bookingReference = attendance.BookingReference,
                className = session.ClassName,
                instructorName = session.InstructorName,
                startTime = session.StartTime,
                format = session.Format,
                quantity = attendance.Quantity,
                hasPackage = packageId != null,
                message = packageId != null
                    ? "Your credit will be used when you check in at the studio."
                    : "Please pay at the front desk upon arrival."
            });
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Immediately release a RESERVED attendance, freeing the capacity slot.
    /// Called by the checkout page's <c>navigator.sendBeacon</c> when the customer
    /// closes the tab or navigates away, and as a fallback by the periodic
    /// <see cref="Services.ReservationCleanupBackgroundService"/> for abandoned reservations.
    /// <para>
    /// Accepts an optional <c>clientId</c> as an ownership guard: when provided,
    /// the attendance's <c>ClientId</c> must match. The beacon call passes it so
    /// a crafted request can't cancel someone else's reservation.
    /// </para>
    /// </summary>
    [AllowAnonymous]
    [HttpPost("release-reservation")]
    public async Task<IActionResult> ReleaseReservation([FromBody] ReleaseReservationRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.AttendanceId))
            return BadRequest(new { message = "attendanceId is required." });

        var released = await _schedulingService.ReleaseReservationAsync(
            request.AttendanceId, request.ClientId);

        return Ok(new { released });
    }

    /// <summary>
    /// Returns the logged-in customer's profile + active package portfolio so
    /// the checkout page can pre-fill contact details and decide whether to
    /// surface <c>PACKAGE_CREDIT</c> as a payment option. The endpoint is
    /// the single source of truth for the &quot;am I a known customer?&quot;
    /// question and replaces several scattered fetches the frontend used to
    /// do (name, phone, packages) with one round-trip.
    ///
    /// <para>
    /// <b>Auth:</b> Customer-only. The <c>clientId</c> claim ties the JWT
    /// back to the CRM Client record auto-linked at registration time. If
    /// the account exists but isn't linked (edge-case for some legacy
    /// migrations), we return 200 with an empty profile so the frontend
    /// degrades to the guest-contact path rather than 401-ing the user out.
    /// </para>
    /// </summary>
    [HttpGet("client-context")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> GetClientContext()
    {
        var clientId = User.FindFirstValue("clientId");
        if (string.IsNullOrWhiteSpace(clientId))
        {
            // Account exists but is unlinked — degrade gracefully so the
            // checkout page falls through to its guest-contact section
            // instead of redirecting away.
            return Ok(new
            {
                clientId = (string?)null,
                clientName = (string?)null,
                clientPhone = (string?)null,
                clientEmail = (string?)null,
                packages = Array.Empty<object>()
            });
        }

        var client = await _clientService.GetClientByIdAsync(clientId);

        // Pull all formats so the frontend can match against any session format
        // without a second round-trip. MAT packages are fetched separately because
        // WalletService treats MAT as a sub-type (MAT wallets also accept GROUP packages
        // but a dedicated MAT package must still appear in the list). DUO likewise needs
        // its own fetch — a Duo Private booking is a PRIVATE-format session, so without
        // this a Duo package would never appear in the checkout page's package list at all.
        var groupPkgs = await _walletService.GetActivePackagesForClientAsync(clientId, "GROUP");
        var privatePkgs = await _walletService.GetActivePackagesForClientAsync(clientId, "PRIVATE");
        var matPkgs = await _walletService.GetActivePackagesForClientAsync(clientId, "MAT");
        var duoPkgs = await _walletService.GetActivePackagesForClientAsync(clientId, "DUO");
        var allActive = groupPkgs.Concat(privatePkgs).Concat(matPkgs).Concat(duoPkgs).DistinctBy(p => p.Id);

        return Ok(new
        {
            clientId,
            clientName = client?.FullName,
            clientPhone = client?.PhoneNumber,
            clientEmail = client?.Email,
            packages = allActive.Select(p => new
            {
                p.Id,
                p.Format,
                p.TotalCredits,
                p.CreditsUsed,
                p.CreditsRemaining,
                p.ExpiryDate,
                p.Status
            })
        });
    }

    /// <summary>
    /// Get booking confirmation details by reference code.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("confirmation/{reference}")]
    public async Task<IActionResult> GetConfirmation(string reference)
    {
        var attendance = await _schedulingService.GetByReferenceAsync(reference);
        if (attendance == null) return NotFound(new { message = "Booking not found." });

        var session = string.IsNullOrEmpty(attendance.CalendarSessionId)
            ? null
            : await _schedulingService.GetSessionByIdAsync(attendance.CalendarSessionId);

        return Ok(new
        {
            attendance.BookingReference,
            attendance.ClientName,
            attendance.Status,
            attendance.BookedAt,
            ClassName = session?.ClassName,
            InstructorName = session?.InstructorName,
            StartTime = session?.StartTime,
            EndTime = session?.EndTime,
            Format = session?.Format
        });
    }

    // ── P4-S02 — Waitlist endpoints ───────────────────────────────────────────

    /// <summary>
    /// P4-S02 — Customer joins the waitlist for a full session.
    /// Authorised: any logged-in Customer. Rate-limited under the
    /// shared <c>auth-login</c> bucket to deter scripted spam.
    /// </summary>
    [HttpPost("waitlist/join")]
    [Authorize(Roles = "Customer")]
    [EnableRateLimiting("auth-login")]
    public async Task<IActionResult> JoinWaitlist([FromBody] JoinWaitlistRequest req)
    {
        var clientId = User.FindFirstValue("clientId");
        if (string.IsNullOrWhiteSpace(clientId)) return Unauthorized();

        if (string.IsNullOrWhiteSpace(req.SessionId))
            return BadRequest(new { message = "SessionId is required." });

        // Pull profile fields from the client record so the entry has
        // accurate denormalised display data for both admin + customer views.
        var client = await _clientService.GetClientByIdAsync(clientId);
        if (client == null) return NotFound(new { message = "Client profile not found." });

        var session = await _schedulingService.GetSessionByIdAsync(req.SessionId);
        if (session == null) return NotFound(new { message = "Session not found." });

        // Auto-match package if not provided (mirrors ReserveSpot behaviour).
        string? packageId = req.PackageId;
        if (string.IsNullOrWhiteSpace(packageId))
        {
            var packages = await _walletService.GetActivePackagesForClientAsync(clientId, session.Format);
            packageId = packages.FirstOrDefault()?.Id;
        }

        var entry = await _waitlistService.JoinAsync(
            req.SessionId,
            clientId,
            client.FullName,
            client.PhoneNumber,
            client.Email,
            packageId,
            req.Goals,
            req.EquipmentType);

        var position = await _waitlistService.GetPositionAsync(req.SessionId, clientId);

        return Ok(new
        {
            success = true,
            entryId = entry.Id,
            position,
            sessionId = entry.CalendarSessionId,
            className = session.ClassName,
            startTime = session.StartTime,
            message = $"You're #{position} on the waitlist. We'll email you if a spot opens up."
        });
    }

    /// <summary>
    /// P4-S02 — Customer's view of their active waitlist entries with
    /// FIFO position + class-detail enrichment. Used by the
    /// my-bookings page's &quot;Your waitlist&quot; section.
    /// </summary>
    [HttpGet("waitlist/me")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> MyWaitlist()
    {
        var clientId = User.FindFirstValue("clientId");
        if (string.IsNullOrWhiteSpace(clientId)) return Ok(Array.Empty<object>());

        var entries = (await _waitlistService.GetMyActiveAsync(clientId)).ToList();
        if (entries.Count == 0) return Ok(Array.Empty<object>());

        // Resolve sessions + positions in batch.
        var sessionIds = entries.Select(e => e.CalendarSessionId).Distinct().ToList();
        var results = new List<object>(entries.Count);
        foreach (var entry in entries)
        {
            var session = await _schedulingService.GetSessionByIdAsync(entry.CalendarSessionId);
            var position = await _waitlistService.GetPositionAsync(entry.CalendarSessionId, clientId);
            results.Add(new
            {
                entryId = entry.Id,
                sessionId = entry.CalendarSessionId,
                joinedAt = entry.JoinedAt,
                position,
                className = session?.ClassName,
                instructorName = session?.InstructorName,
                instructorPhotoUrl = session?.InstructorPhotoUrl,
                format = session?.Format ?? "GROUP",
                level = session?.DifficultyLevel,
                focusArea = session?.FocusArea,
                startTime = session?.StartTime,
                endTime = session?.EndTime,
                durationMinutes = session != null ? (int)(session.EndTime - session.StartTime).TotalMinutes : 60,
                equipmentType = entry.EquipmentType ?? session?.EquipmentType
            });
        }
        return Ok(results);
    }

    /// <summary>
    /// P4-S02 — Customer leaves the waitlist. Ownership-guarded:
    /// the entry's <c>ClientId</c> must equal the caller's JWT <c>clientId</c>
    /// claim, otherwise we return 404 (the entry effectively doesn't exist
    /// from this caller's perspective).
    /// </summary>
    [HttpDelete("waitlist/{entryId}")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> LeaveWaitlist(string entryId)
    {
        var clientId = User.FindFirstValue("clientId");
        if (string.IsNullOrWhiteSpace(clientId)) return Unauthorized();

        var ok = await _waitlistService.LeaveAsync(clientId, entryId);
        if (!ok) return NotFound(new { message = "Waitlist entry not found or already left." });
        return Ok(new { success = true, message = "Removed from the waitlist." });
    }

    /// <summary>
    /// P4-S02 — Admin-visible FIFO queue for a session. Read-only:
    /// admin uses the existing AdminAddStudentAsync to override
    /// capacity manually if needed (Q4-S02-6A).
    /// </summary>
    [HttpGet("session/{sessionId}/waitlist")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> GetSessionWaitlist(string sessionId)
    {
        var entries = await _waitlistService.GetActiveForSessionAsync(sessionId);
        return Ok(entries.Select((e, i) => new
        {
            entryId = e.Id,
            position = i + 1,
            clientId = e.ClientId,
            clientName = e.ClientName,
            clientPhone = e.ClientPhone,
            clientEmail = e.ClientEmail,
            joinedAt = e.JoinedAt,
        }));
    }

    /// <summary>
    /// SPM-71 — Resolves the equipment NAME list for a session in the public
    /// schedule response. New sessions carry the denormalised
    /// <see cref="CalendarSession.EquipmentTypes"/>; old documents only have the
    /// singular <see cref="CalendarSession.EquipmentType"/>, which we surface as a
    /// single-element list for backward compatibility. Blank entries are dropped.
    /// </summary>
    private static List<string> ResolveEquipmentTypes(CalendarSession s)
    {
        var names = (s.EquipmentTypes ?? new List<string>())
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToList();

        if (names.Count == 0 && !string.IsNullOrWhiteSpace(s.EquipmentType))
            names.Add(s.EquipmentType!);

        return names;
    }
}

public class JoinWaitlistRequest
{
    public string SessionId { get; set; } = null!;
    public string? PackageId { get; set; }
    public string? Goals { get; set; }
    public string? EquipmentType { get; set; }
}

public class IdentifyRequest
{
    public string? Phone { get; set; }
    public string? Email { get; set; }
}

public class ReserveRequest
{
    public string SessionId { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string Phone { get; set; } = null!;
    public string? Email { get; set; }
    public string? PackageId { get; set; }

    // Customer Booking Portal — Private class fields
    public string? Goals { get; set; }
    public string? EquipmentType { get; set; }

    /// <summary>
    /// Number of seats this customer wants to book (Issue #3). Defaults to 1.
    /// Server-clamped to 1 for PRIVATE sessions; capped at remaining capacity.
    /// </summary>
    public int Quantity { get; set; } = 1;

    /// <summary>Marketing attribution — where this booking came from (instagram, facebook, tiktok, google, referral, …).</summary>
    public string? MarketingSource { get; set; }

    /// <summary>Optional extra attribution detail (UTM medium/campaign or referrer host).</summary>
    public string? MarketingDetail { get; set; }

    /// <summary>Claimed booking-page offer, if any — its promo code + type (BRING_A_FRIEND / BOGO / FREE_SOCKS / DISCOUNT).</summary>
    public string? PromoCode { get; set; }
    public string? OfferType { get; set; }
}

public class ReleaseReservationRequest
{
    public string AttendanceId { get; set; } = null!;
    /// <summary>
    /// Optional ownership guard — when provided, the attendance's <c>ClientId</c>
    /// must match. Prevents one customer from releasing another's reservation.
    /// </summary>
    public string? ClientId { get; set; }
}
