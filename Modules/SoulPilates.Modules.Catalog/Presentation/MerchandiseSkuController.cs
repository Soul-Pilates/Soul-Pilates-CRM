using SoulPilates.Modules.Administration.Contracts;
using SoulPilates.Modules.Catalog.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SoulPilates.Modules.Catalog.Presentation;

[ApiController]
[Route("api/merchandise")]
[Authorize] // SKU lookups are admin OR receptionist (POS).
public class MerchandiseSkuController : ControllerBase
{
    private readonly IMerchandiseSkuService _skuService;
    private readonly IAuditLogger _audit;

    public MerchandiseSkuController(IMerchandiseSkuService skuService, IAuditLogger audit)
    {
        _skuService = skuService;
        _audit = audit;
    }

    /// <summary>All SKUs across all products. Admin merch list uses this for the reorder-pill roll-up.</summary>
    [HttpGet("skus")]
    public async Task<IActionResult> GetAll() =>
        Ok(await _skuService.GetAllAsync());

    /// <summary>SKUs for one product. POS variant picker reads this when a MERCHANDISE tile is clicked.</summary>
    [HttpGet("{productId}/skus")]
    public async Task<IActionResult> GetByProduct(string productId) =>
        Ok(await _skuService.GetByProductIdAsync(productId));

    [HttpGet("skus/{id}")]
    public async Task<IActionResult> GetById(string id)
    {
        var sku = await _skuService.GetByIdAsync(id);
        return sku is null ? NotFound() : Ok(sku);
    }

    [HttpPost("skus")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Create([FromBody] MerchandiseSku sku)
    {
        try
        {
            var created = await _skuService.CreateAsync(sku);
            return Ok(created);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPut("skus/{id}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Update(string id, [FromBody] MerchandiseSku sku)
    {
        try
        {
            await _skuService.UpdateAsync(id, sku);
            return Ok();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Give away stock without a sale — e.g. a free grip-sock pair rewarded for a
    /// Google review. Deducts <paramref name="qty"/> (default 1) from the SKU's
    /// shared stock and records an audit entry so giveaways stay traceable. No
    /// invoice / client is involved (quick free hand-out). Returns 409 if the
    /// variant is out of stock. Available to POS staff (Admin + Receptionist).
    /// </summary>
    [HttpPost("skus/{id}/giveaway")]
    [Authorize(Roles = "Admin,Receptionist,HeadInstructor,Manager")]
    public async Task<IActionResult> GiveAway(string id, [FromQuery] int qty = 1, [FromQuery] string? reason = null)
    {
        if (qty <= 0) return BadRequest(new { error = "Quantity must be greater than zero." });

        var sku = await _skuService.GetByIdAsync(id);
        if (sku is null) return NotFound();

        var ok = await _skuService.TryDeductAsync(id, qty);
        if (!ok)
            return Conflict(new { error = $"Only {sku.StockQuantity} in stock for {sku.VariantColor}/{sku.VariantSize}." });

        var label = $"{sku.VariantColor}/{sku.VariantSize}".Trim('/');
        await _audit.LogAsync(
            action: "GIVEAWAY",
            entityType: "MerchandiseSku",
            entityId: id,
            entityLabel: label,
            after: new { qty, reason = reason ?? "Google review reward" });

        var fresh = await _skuService.GetByIdAsync(id);
        return Ok(new { stockQuantity = fresh?.StockQuantity ?? 0 });
    }

    [HttpDelete("skus/{id}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Delete(string id)
    {
        try
        {
            await _skuService.DeleteAsync(id);
            return Ok();
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { error = ex.Message });
        }
    }
}
