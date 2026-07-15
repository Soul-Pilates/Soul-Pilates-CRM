using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;

namespace SoulPilates.API.Controllers;

/// <summary>
/// Promo-code endpoints. Phase-3 slice P3-S12, SOW §11.3.
///
/// <para>
/// Two surface layers:
/// </para>
/// <list type="bullet">
/// <item><description><b>Admin (auth):</b> CRUD over <see cref="Promotion"/>.</description></item>
/// <item><description>
/// <b>Public (anonymous):</b> a single <see cref="Preview"/> endpoint that
/// returns a redacted <see cref="PromoPreviewResult"/>. Used by the POS
/// (with admin auth, but the service-level guard works for either caller)
/// and — in a future slice — by the customer-portal checkout.
/// </description></item>
/// </list>
/// </summary>
[ApiController]
[Route("api/promotions")]
public class PromotionController : ControllerBase
{
    private readonly IPromotionService _promotions;

    public PromotionController(IPromotionService promotions)
    {
        _promotions = promotions;
    }

    // ── Admin (auth) ───────────────────────────────────────────────────

    [HttpGet]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor")]
    public async Task<IActionResult> List([FromQuery] bool? active)
    {
        var list = await _promotions.ListAsync(active);
        return Ok(list);
    }

    [HttpGet("{id}")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor")]
    public async Task<IActionResult> Get(string id)
    {
        var promo = await _promotions.GetAsync(id);
        return promo is null ? NotFound() : Ok(promo);
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Create([FromBody] Promotion body)
    {
        if (body is null) return BadRequest(new { message = "Body required." });
        if (string.IsNullOrWhiteSpace(body.Code))
            return BadRequest(new { message = "Code is required." });
        if (body.Type != "PERCENT_OFF" && body.Type != "FIXED_OFF")
            return BadRequest(new { message = "Type must be PERCENT_OFF or FIXED_OFF." });
        if (body.Value <= 0)
            return BadRequest(new { message = "Value must be positive." });
        if (body.Type == "PERCENT_OFF" && body.Value > 100)
            return BadRequest(new { message = "Percent value cannot exceed 100." });

        try
        {
            var created = await _promotions.CreateAsync(body);
            return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    [HttpPut("{id}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Update(string id, [FromBody] Promotion body)
    {
        if (body is null) return BadRequest(new { message = "Body required." });
        if (body.Type == "PERCENT_OFF" && body.Value > 100)
            return BadRequest(new { message = "Percent value cannot exceed 100." });

        var ok = await _promotions.UpdateAsync(id, body);
        return ok ? Ok() : NotFound();
    }

    [HttpDelete("{id}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Delete(string id)
    {
        var ok = await _promotions.DeactivateAsync(id);
        return ok ? NoContent() : NotFound();
    }

    // ── Public preview (anonymous) ─────────────────────────────────────

    /// <summary>
    /// Request body for the public preview endpoint. Lean shape — only
    /// the fields the validator needs.
    /// </summary>
    public class PreviewRequest
    {
        public string Code { get; set; } = string.Empty;
        public decimal SubtotalVnd { get; set; }
        public string[]? ProductTypes { get; set; }
        public string? ClientId { get; set; }
    }

    /// <summary>
    /// Validate a code against the supplied cart context. Anonymous.
    ///
    /// <para>
    /// Response shape is a <see cref="PromoPreviewResult"/>; on failure
    /// the <c>reason</c> is a single generic sentence so the endpoint
    /// can't be used to enumerate codes. See
    /// <see cref="IPromotionService.PreviewAsync"/> for the full rule.
    /// </para>
    /// </summary>
    [HttpPost("preview")]
    [AllowAnonymous]
    public async Task<IActionResult> Preview([FromBody] PreviewRequest req)
    {
        if (req is null || string.IsNullOrWhiteSpace(req.Code))
        {
            return Ok(new PromoPreviewResult(
                IsValid: false,
                Reason: "This code can't be used on this cart.",
                PromotionId: null,
                DiscountVnd: 0,
                Label: null));
        }

        var subtotal = Math.Max(0, req.SubtotalVnd);
        var types = (req.ProductTypes ?? Array.Empty<string>()).ToList();
        var result = await _promotions.PreviewAsync(req.Code, subtotal, types, req.ClientId);
        return Ok(result);
    }

    // ── Redemption (auth) ──────────────────────────────────────────────

    public class RedeemRequest
    {
        public string PromotionId { get; set; } = null!;
        public string InvoiceId { get; set; } = null!;
        public string ClientId { get; set; } = null!;
        public decimal DiscountApplied { get; set; }
        public string? CodeSnapshot { get; set; }
    }

    /// <summary>
    /// Atomically redeem a promotion against an invoice. Called by the
    /// POS frontend after <c>POST /api/invoices</c> succeeds.
    ///
    /// <para>
    /// Mirrors <c>POST /api/voucher-batches/redeem</c>: returns 409
    /// (Conflict) when the promotion is exhausted between preview and
    /// redemption so the receptionist gets a clear toast and the invoice
    /// is left without the link (the manual TotalDiscount on the invoice
    /// will still stand — admin can adjust if needed).
    /// </para>
    /// </summary>
    [HttpPost("redeem")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor")]
    public async Task<IActionResult> Redeem([FromBody] RedeemRequest req)
    {
        try
        {
            var redemption = await _promotions.RedeemAsync(
                req.PromotionId, req.InvoiceId, req.ClientId,
                req.DiscountApplied, req.CodeSnapshot ?? string.Empty);
            return Ok(redemption);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }
}
