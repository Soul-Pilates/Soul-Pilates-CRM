using SoulPilates.Modules.Accounting.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SoulPilates.Modules.Accounting.Presentation;

[ApiController]
[Route("api/owners")]
[Authorize(Roles = "Admin")]
public class OwnerController : ControllerBase
{
    private readonly IOwnerService _service;

    public OwnerController(IOwnerService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
        => Ok(await _service.ListAsync(ct));

    [HttpGet("{profileId}")]
    public async Task<IActionResult> Get(string profileId, CancellationToken ct)
    {
        var view = await _service.GetAsync(profileId, ct);
        return view is null ? NotFound() : Ok(view);
    }

    [HttpPost]
    public async Task<IActionResult> Upsert([FromBody] OwnerUpsertRequest request, CancellationToken ct)
    {
        try
        {
            var saved = await _service.UpsertAsync(request, ct);
            return Ok(saved);
        }
        catch (InvalidOperationException ex)
        {
            // Service-layer validation (equity sum, bad input) → 400 with the
            // verbatim message so the admin UI can render it inline.
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpDelete("{profileId}")]
    public async Task<IActionResult> Delete(string profileId, CancellationToken ct)
    {
        await _service.DeleteAsync(profileId, ct);
        return NoContent();
    }
}
