using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Modules.Payments.Contracts;

namespace SoulPilates.Modules.Payments.Presentation;

[ApiController, Authorize(Roles = "Admin,Accountant")]
[Route("api/payment/reconciliation")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ReconciliationController(IReconciliation service) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct, bool resolved = false, string? search = null, int page = 1)
    {
        if (page is < 1 or > 100000 || search?.Length > 100) return BadRequest();
        return Ok(await service.ListAsync(resolved, search, page, ct));
    }

    [HttpPost("decision")]
    public async Task<IActionResult> Decide(ReviewDecision input, CancellationToken ct)
    {
        var actor = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(actor)) return Forbid();
        if (string.IsNullOrWhiteSpace(input.Id) || string.IsNullOrWhiteSpace(input.Note) || input.Note.Length > 500)
            return BadRequest();
        return await service.DecideAsync(input, actor, ct) ? NoContent() : Conflict();
    }

    [HttpPost("sync")]
    public async Task<IActionResult> Sync(CancellationToken ct)
    {
        try
        {
            var result = await service.SyncAsync(false, ct);
            return result == null ? Conflict(new { message = "SEPAY.NOT_CONFIGURED" }) : Ok(result);
        }
        catch (InvalidOperationException ex) when (ex.Message == "PAYMENT.BUSY") { return StatusCode(429); }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or System.Text.Json.JsonException
            or KeyNotFoundException or FormatException or TaskCanceledException)
        { return StatusCode(502, new { message = "SEPAY.SYNC_FAILED" }); }
    }
}
