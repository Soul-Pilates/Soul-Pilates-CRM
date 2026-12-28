using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Interfaces;

namespace SoulPilates.API.Controllers;

[ApiController]
[Route("api/customer")]
public sealed class CustomerBookingController(
    ICustomerBookingService bookingService, ISettingsService settingsService) : ControllerBase
{
    // ── GET /api/customer/my-bookings ─────────────────────────────────────────
    [HttpGet("my-bookings")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> MyBookings()
    {
        var clientId = User.FindFirstValue("clientId");
        if (string.IsNullOrWhiteSpace(clientId)) return Ok(Array.Empty<object>());

        var bookings = await bookingService.GetMyBookingsEnrichedAsync(clientId);
        return Ok(bookings);
    }

    // ── POST /api/customer/cancel-booking/{id} ────────────────────────────────
    /// <summary>
    /// Cancel a booking. SPM-110: an optional body may carry
    /// <see cref="CancelBookingRequest.SeatsToCancel"/> to release only some seats
    /// of a multi-seat group booking. Omitting the body (or passing a count that
    /// meets/exceeds the booking's Quantity) performs the legacy full cancel, so
    /// existing callers are unaffected.
    /// </summary>
    [HttpPost("cancel-booking/{attendanceId}")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> CancelBooking(string attendanceId, [FromBody] CancelBookingRequest? req = null)
    {
        var clientId = User.FindFirstValue("clientId");
        if (string.IsNullOrWhiteSpace(clientId)) return Unauthorized();

        try
        {
            var result = await bookingService.CancelBookingAsync(clientId, attendanceId, req?.SeatsToCancel);
            return Ok(result);
        }
        catch (UnauthorizedAccessException ex)
        {
            // P1-S13: distinct from a failed-auth 401 - the JWT is valid but the
            // resource isn't theirs. Maps to spec's "403 if attendance.ClientId mismatch".
            return StatusCode(403, new { message = ex.Message });
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("cancel-policy")]
    [AllowAnonymous]
    public async Task<IActionResult> CancelPolicy(CancellationToken ct)
    {
        var settings = await settingsService.GetAsync(ct);
        return Ok(new
        {
            // Legacy fields (kept for backward compat with older clients)
            cancelWindowHoursGroup = settings.CancelWindowHoursGroup,
            cancelWindowHoursPrivate = settings.CancelWindowHoursPrivate,
            // Per-payment-method windows
            cancelWindowHoursCreditGroup = settings.CancelWindowHoursCreditGroup,
            cancelWindowHoursCreditPrivate = settings.CancelWindowHoursCreditPrivate,
            cancelWindowHoursOnlineGroup = settings.CancelWindowHoursOnlineGroup,
            cancelWindowHoursOnlinePrivate = settings.CancelWindowHoursOnlinePrivate,
            cancelWindowHoursStudioGroup = settings.CancelWindowHoursStudioGroup,
            cancelWindowHoursStudioPrivate = settings.CancelWindowHoursStudioPrivate,
            // Reschedule configuration
            enableLateReschedule = settings.EnableLateReschedule,
            lateRescheduleMaxPerMonth = settings.LateRescheduleMaxPerMonth,
            lateRescheduleMode = settings.LateRescheduleMode,
            lateRescheduleEligibleMethods = settings.LateRescheduleEligibleMethods,
            // P4-S02: Waitlist master switch — tells the booking page whether to show the join-waitlist CTA.
            enableWaitlistSystem = settings.EnableWaitlistSystem,
            // Customer sign-up email verification toggle — tells the register/success page
            // whether to show the "check your email" state vs auto-login.
            enableSignUpEmailVerification = settings.EnableSignUpEmailVerification,
            // Guest checkout toggle — booking page uses this to gate the Book button
            // without requiring a separate settings fetch.
            allowGuestCheckout = settings.AllowGuestCheckout,
        });
    }


    // ── POST /api/customer/reschedule-booking/{attendanceId} ──────────────────
    [HttpPost("reschedule-booking/{attendanceId}")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> RescheduleBooking(string attendanceId, [FromBody] RescheduleRequest req)
    {
        var clientId = User.FindFirstValue("clientId");
        if (string.IsNullOrWhiteSpace(clientId)) return Unauthorized();

        if (string.IsNullOrWhiteSpace(req.NewSessionId))
            return BadRequest(new { message = "NewSessionId is required." });

        try
        {
            var result = await bookingService.RescheduleBookingAsync(clientId, attendanceId, req.NewSessionId);
            return Ok(result);
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(403, new { message = ex.Message });
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    // ── GET /api/customer/reschedule-eligibility ──────────────────────────────
    [HttpGet("reschedule-eligibility")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> RescheduleEligibility()
    {
        var clientId = User.FindFirstValue("clientId");
        if (string.IsNullOrWhiteSpace(clientId)) return Unauthorized();

        var (eligible, remaining, max) = await bookingService.GetRescheduleEligibilityAsync(clientId);
        return Ok(new { eligible, remaining, max });
    }

    // ── POST /api/customer/reset-reschedule-grace/{clientId} ─────────────────
    /// <summary>
    /// Admin-only: reset a client's late-reschedule grace from the admin
    /// client profile. The <c>clientId</c> param is the CRM Client.Id,
    /// NOT the CustomerAccount.Id.
    /// </summary>
    [HttpPost("reset-reschedule-grace/{clientId}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> ResetRescheduleGrace(string clientId)
    {
        var ok = await bookingService.ResetRescheduleGraceAsync(clientId);
        if (!ok) return NotFound(new { message = "Customer account not found." });
        return Ok(new { success = true, message = "Reschedule grace has been reset." });
    }

    // ── GET /api/customer/my-packages ─────────────────────────────────────────
    [HttpGet("my-packages")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> MyPackages()
    {
        var clientId = User.FindFirstValue("clientId");
        if (string.IsNullOrWhiteSpace(clientId)) return Ok(Array.Empty<object>());

        var packages = await bookingService.GetMyPackagesAsync(clientId);
        return Ok(packages.Select(p => new
        {
            p.Id,
            p.Format,
            p.TotalCredits,
            p.CreditsUsed,
            p.CreditsRemaining,
            p.ActivationDate,
            p.ExpiryDate,
            p.Status,
            p.FractionalValuePerClass
        }));
    }
}

public class RescheduleRequest
{
    public string NewSessionId { get; set; } = null!;
}
