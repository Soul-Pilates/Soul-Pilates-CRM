using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;

namespace SoulPilates.API.Controllers;

[ApiController]
[Route("api/voucher-batches")]
[Authorize(Roles = "Admin,Receptionist,HeadInstructor")]
public class VoucherController : ControllerBase
{
    private readonly IVoucherService _vouchers;

    public VoucherController(IVoucherService vouchers)
    {
        _vouchers = vouchers;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? partnerId)
    {
        var batches = await _vouchers.ListBatchesAsync(partnerId);
        return Ok(batches);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> Get(string id)
    {
        var batch = await _vouchers.GetBatchAsync(id);
        return batch == null ? NotFound() : Ok(batch);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] VoucherBatch body)
    {
        if (string.IsNullOrWhiteSpace(body.PartnerId))
            return BadRequest(new { message = "PartnerId is required." });
        if (body.Quantity <= 0)
            return BadRequest(new { message = "Quantity must be positive." });

        var created = await _vouchers.CreateBatchAsync(body);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> Update(string id, [FromBody] VoucherBatch body)
    {
        var ok = await _vouchers.UpdateBatchAsync(id, body);
        return ok ? Ok() : NotFound();
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(string id)
    {
        var ok = await _vouchers.DeleteBatchAsync(id);
        return ok ? NoContent() : NotFound();
    }

    /// <summary>
    /// Active batches - used by the POS dropdown.
    /// "Active" means the batch is not expired and still has remaining vouchers.
    /// </summary>
    [HttpGet("active")]
    public async Task<IActionResult> Active()
    {
        var batches = await _vouchers.ListActiveBatchesAsync();
        return Ok(batches);
    }

    public class RedeemRequest
    {
        public string BatchId { get; set; } = null!;
        public string InvoiceId { get; set; } = null!;
        public string ClientId { get; set; } = null!;
        public decimal DiscountApplied { get; set; }
    }

    /// <summary>
    /// Atomically redeem one voucher from a batch and back-link to the invoice.
    /// Returns 409 (Conflict) when the batch is exhausted or expired so the
    /// frontend can show a clear "voucher no longer available" toast.
    /// </summary>
    [HttpPost("redeem")]
    public async Task<IActionResult> Redeem([FromBody] RedeemRequest req)
    {
        try
        {
            var redemption = await _vouchers.RedeemAsync(
                req.BatchId, req.InvoiceId, req.ClientId, req.DiscountApplied);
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
