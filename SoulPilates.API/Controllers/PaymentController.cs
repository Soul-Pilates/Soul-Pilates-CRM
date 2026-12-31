using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.Interfaces;
using SoulPilates.Services;
using System.IO;
using System.Threading.Tasks;

namespace SoulPilates.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class PaymentController : ControllerBase
{
    private readonly IPaymentService _paymentService;
    private readonly ISchedulingService _schedulingService;
    private readonly ISettingsService _settingsService;

    public PaymentController(IPaymentService paymentService, ISchedulingService schedulingService, ISettingsService settingsService)
    {
        _paymentService = paymentService;
        _schedulingService = schedulingService;
        _settingsService = settingsService;
    }

    /// <summary>
    /// Get a price quote for a given session and payment method.
    /// Returns the base session fee, amount due now (including any online fee), and fee breakdown.
    /// <para>
    /// <c>quantity</c> defaults to 1; group classes use this to multiply the
    /// session fee for multi-seat bookings. <c>clientId</c> is sourced from the
    /// authenticated principal when present, but can also be passed explicitly
    /// (anonymous-quote path used by the booking page before the customer
    /// finalises auth). Upsell suggestions are admin-configurable; an empty
    /// <c>upsells</c> list means none are eligible or the feature is off.
    /// </para>
    /// </summary>
    [HttpGet("quote")]
    public async Task<IActionResult> Quote(
        [FromQuery] string sessionId,
        [FromQuery] string paymentMethod,
        [FromQuery] int quantity = 1,
        [FromQuery] string? clientId = null,
        [FromQuery] string? offerType = null)
    {
        var session = await _schedulingService.GetSessionByIdAsync(sessionId);
        if (session == null) return NotFound(new { message = "Session not found." });

        // Prefer the authenticated principal — keeps clients from masquerading.
        // Fall back to the query param for the anonymous browse path.
        var resolvedClientId = User?.FindFirst("clientId")?.Value
            ?? User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            ?? clientId;

        try
        {
            // Resolve the drop-in price: prefer the session's snapshotted price, but
            // fall back to the blueprint's current price for sessions materialized before
            // the price was set (avoids PAYMENT.MISSING_SESSION_FEE for those sessions).
            var sessionFee = session.DropInPrice;
            if (sessionFee is null && !string.IsNullOrWhiteSpace(session.ClassBlueprintId))
            {
                var bp = await _schedulingService.GetBlueprintByIdAsync(session.ClassBlueprintId);
                if (bp != null) sessionFee = bp.DropInPrice;
            }

            // Bring-a-friend: one seat is free — discount = one session fee when
            // 2+ seats are booked. (Other offer types don't discount the class price.)
            var promoDiscount = 0m;
            if (string.Equals(offerType, "BRING_A_FRIEND", StringComparison.OrdinalIgnoreCase)
                && quantity >= 2 && sessionFee is > 0m)
                promoDiscount = sessionFee.Value;

            var q = await _paymentService.QuotePriceAsync(
                session.Format,
                paymentMethod,
                customSessionFee: sessionFee,
                quantity: quantity,
                clientId: resolvedClientId,
                promoDiscount: promoDiscount);
            return Ok(new
            {
                sessionFee = q.SessionFee,
                amountDueNow = q.AmountDueNow,
                amountDueAtStudio = q.AmountDueAtStudio,
                depositPercentage = q.DepositPercentage,
                feeAmount = q.FeeAmount,
                feePercentage = q.FeePercentage,
                currency = q.Currency,
                quantity = q.Quantity,
                promoDiscount = q.PromoDiscount,
                upsells = q.Upsells.Select(u => new
                {
                    productId = u.ProductId,
                    name = u.Name,
                    description = u.Description,
                    formatRestriction = u.FormatRestriction,
                    basePrice = u.BasePrice,
                    credits = u.Credits,
                    validityDays = u.ValidityDays,
                    pricePerClass = u.PricePerClass,
                    savingsPercentage = u.SavingsPercentage,
                }),
            });
        }
        catch (System.ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Public (no auth) checkout configuration endpoint.
    /// Returns admin-configured flags controlling which payment options appear at checkout
    /// and the partial payment label the customer sees.
    /// </summary>
    [HttpGet("checkout-settings")]
    [AllowAnonymous]
    public async Task<IActionResult> GetCheckoutSettings([FromServices] IPayOsGateway gateway, CancellationToken ct)
    {
        var s = await _settingsService.GetAsync(ct);
        return Ok(new
        {
            allowOnlinePayment = s.AllowOnlinePayment && (HttpContext.RequestServices.GetService<ISePaySource>() is { } source
                ? (await source.LoadAsync()).Enabled : (await gateway.StatusAsync()).Enabled),
            allowPartialPayment = s.AllowPartialPayment,
            allowFullPayment = s.AllowFullPayment,
            allowPayAtStudio = s.AllowPayAtStudio,
            depositPercentage = s.DepositPercentage,
            onlinePaymentFeePercentage = 0,
            partialPaymentLabelEn = s.PartialPaymentLabelEn,
            partialPaymentLabelVi = s.PartialPaymentLabelVi,
            enableCheckoutPackageUpsell = s.EnableCheckoutPackageUpsell,
            upsellHideForActivePackageHolders = s.UpsellHideForActivePackageHolders,
            upsellHeadlineEn = s.UpsellHeadlineEn,
            upsellHeadlineVi = s.UpsellHeadlineVi,
            upsellPackageIdGroup = s.UpsellPackageIdGroup,
            upsellPackageIdPrivate = s.UpsellPackageIdPrivate,
            upsellPackageIdMixed = s.UpsellPackageIdMixed,
            // P5-S01: Reservation system
            enableReservationSystem = s.EnableReservationSystem,
            reservationExpiryMinutes = s.ReservationExpiryMinutes,
            // Guest checkout toggle — false by default; admin must opt in
            allowGuestCheckout = s.AllowGuestCheckout,
        });
    }

    [HttpPost("sepay/cancel-booking")]
    [HttpPost("payos/cancel-booking")]
    public async Task<IActionResult> CancelBookingQr([FromServices] IPayOsService service,
        [FromBody] CancelBookingQrRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.AttendanceId) || request.OrderCode <= 0) return BadRequest();
        var clientId = User.IsInRole("Customer") ? User.FindFirst("clientId")?.Value : null;
        try
        {
            var status = await service.CancelBookingQrAsync(request.AttendanceId, request.OrderCode,
                clientId, request.GuestToken);
            return Ok(new { status });
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (Exception) { return Conflict(new { message = "PAYMENT.CHECK_BOOKING" }); }
    }

    [HttpPost("create-intent")]
    public async Task<IActionResult> CreateIntent([FromBody] CreateIntentRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.AttendanceId) || string.IsNullOrWhiteSpace(request.PaymentMethod))
            return BadRequest();
        var clientId = User.IsInRole("Customer") ? User.FindFirst("clientId")?.Value : null;
        try
        {
            return Ok(await _paymentService.CreateIntentAsync(request.AttendanceId, request.PaymentMethod,
                clientId, request.GuestToken));
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (Exception) { return Conflict(new { message = "PAYMENT.CHECK_BOOKING" }); }
    }

    [Authorize(Roles = "Admin,Receptionist,HeadInstructor,Accountant,Customer")]
    [HttpPost("sepay/balance")]
    [HttpPost("payos/balance")]
    public async Task<IActionResult> Balance([FromServices] IPayOsService service, [FromBody] BalanceRequest request)
    {
        var customer = User.IsInRole("Customer");
        string? staffId = customer ? null : User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        try
        {
            return Ok(await service.BalanceAsync(request.AttendanceId,
                customer ? User.FindFirst("clientId")?.Value : null, staffId, request.Method, request.Expected, request.CashOrderCode));
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (InvalidOperationException ex) when (ex.Message is "PAYMENT.BUSY" or "SEPAY.DISABLED" or "PAYOS.DISABLED" or "PAYMENT.BALANCE_CHANGED")
        { return Conflict(new { message = ex.Message }); }
        catch (Exception) { return Conflict(new { message = "PAYMENT.CHECK_BALANCE" }); }
    }

    [AllowAnonymous, HttpPost("sepay/webhook"), RequestSizeLimit(65536)]
    public async Task<IActionResult> SePayWebhook([FromServices] PaymentService service)
    {
        var source = HttpContext.RequestServices.GetService<ISePaySource>();
        if (source == null) return Unauthorized();
        var config = await source.LoadAsync();
        using var body = new MemoryStream();
        await Request.Body.CopyToAsync(body, HttpContext.RequestAborted);
        var bytes = body.ToArray();
        if (!config.Authenticate(Request.Headers["X-SePay-Timestamp"].ToString(),
            Request.Headers["X-SePay-Signature"].ToString(), bytes)) return Unauthorized();
        SePay.Transfer? transfer;
        try { transfer = System.Text.Json.JsonSerializer.Deserialize<SePay.Transfer>(bytes, System.Text.Json.JsonSerializerOptions.Web); }
        catch (System.Text.Json.JsonException) { return BadRequest(); }
        if (transfer == null || transfer.Id <= 0) return BadRequest();
        return Ok(new { success = await service.ReceiveSePayAsync(transfer) });
    }

    [AllowAnonymous, HttpPost("payos/webhook"), RequestSizeLimit(65536)]
    public async Task<IActionResult> PayOsWebhook([FromServices] IPayOsService service, [FromBody] System.Text.Json.JsonElement payload)
    {
        try { return await service.WebhookAsync(payload) ? Ok() : BadRequest(); }
        catch (Exception) { return StatusCode(503); }
    }

    [HttpGet("sepay/status")]
    [AllowAnonymous, HttpGet("payos/status"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Status([FromServices] IPayOsService service, long orderCode, string linkId)
    {
        if (string.IsNullOrWhiteSpace(linkId)) return BadRequest();
        var status = await service.StatusAsync(orderCode, linkId);
        return status == null ? NotFound() : Ok(new { status });
    }

    /// <summary>
    /// Stripe webhook receiver. Verifies signature, deduplicates by Stripe event id, and applies side effects exactly once.
    /// Returns:
    ///   200 — processed, replayed (already-seen event), or unsupported event type acknowledged.
    ///   400 — invalid Stripe signature.
    ///   503 — Stripe payments are disabled on this server.
    /// </summary>
    [HttpPost("webhook")]
    public async Task<IActionResult> Webhook()
    {
        using var reader = new StreamReader(Request.Body);
        var payload = await reader.ReadToEndAsync();
        var signature = Request.Headers["Stripe-Signature"].ToString();

        var outcome = await _paymentService.HandleWebhookAsync(payload, signature);
        return outcome switch
        {
            WebhookOutcome.Disabled =>
                StatusCode(503, new { message = "Stripe payments are not enabled on this server." }),
            WebhookOutcome.BadSignature =>
                BadRequest(new { message = "Invalid Stripe signature." }),
            WebhookOutcome.Replayed
                or WebhookOutcome.Processed
                or WebhookOutcome.UnsupportedEvent => Ok(new { outcome = outcome.ToString() }),
            _ => StatusCode(500, new { message = "Unexpected webhook outcome." })
        };
    }
}

public class CreateIntentRequest
{
    public string AttendanceId { get; set; } = null!;
    public string PaymentMethod { get; set; } = null!;
    public string? GuestToken { get; set; }
}

public sealed record CancelBookingQrRequest(string AttendanceId, long OrderCode, string? GuestToken);
public sealed record BalanceRequest(string AttendanceId, string Method, decimal? Expected, long? CashOrderCode = null);
