using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Modules.Equipment.Contracts;

namespace SoulPilates.Modules.Equipment.Presentation;

[ApiController]
[Route("api/equipment")]
public class EquipmentController : ControllerBase
{
    private readonly IEquipmentService _equipment;

    public EquipmentController(IEquipmentService equipment)
    {
        _equipment = equipment;
    }

    // ── Public (customer-facing) ──────────────────────────────────────────────

    /// <summary>
    /// Returns all ACTIVE equipment items ordered by SortOrder.
    /// Used by the customer booking page to build the dynamic equipment filter pills.
    /// No authentication required.
    /// </summary>
    [HttpGet("public")]
    [AllowAnonymous]
    public async Task<IActionResult> GetPublicList(CancellationToken ct)
    {
        var items = await _equipment.GetActiveAsync(ct);
        return Ok(items);
    }

    // ── Admin CRUD (Admin-only) ───────────────────────────────────────────────

    /// <summary>Returns all equipment items (active and inactive) for admin management.</summary>
    [HttpGet]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> GetAll(CancellationToken ct)
    {
        var items = await _equipment.GetAllAsync(ct);
        return Ok(items);
    }

    /// <summary>Returns a single equipment item by id.</summary>
    [HttpGet("{id}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> GetById(string id, CancellationToken ct)
    {
        var item = await _equipment.GetByIdAsync(id, ct);
        if (item is null) return NotFound(new { error = "Equipment not found" });
        return Ok(item);
    }

    /// <summary>Creates a new equipment item.</summary>
    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Create([FromBody] EquipmentDto payload, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(payload.Name))
            return BadRequest(new { error = "Equipment name is required." });

        var created = await _equipment.CreateAsync(payload, ct);
        return Created($"/api/equipment/{created.Id}", created);
    }

    /// <summary>Replaces an existing equipment item (full update).</summary>
    [HttpPut("{id}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Update(string id, [FromBody] EquipmentDto payload, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(payload.Name))
            return BadRequest(new { error = "Equipment name is required." });

        try
        {
            var updated = await _equipment.UpdateAsync(id, payload, ct);
            return Ok(updated);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { error = "Equipment not found" });
        }
    }

    /// <summary>Deletes an equipment item. Does not affect existing blueprint references.</summary>
    [HttpDelete("{id}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Delete(string id, CancellationToken ct)
    {
        await _equipment.DeleteAsync(id, ct);
        return NoContent();
    }
}
