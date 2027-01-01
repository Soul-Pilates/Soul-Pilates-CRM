using SoulPilates.Modules.Reporting.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SoulPilates.Modules.Reporting.Presentation;

[ApiController]
[Route("api/cash-reconciliation")]
[Authorize(Roles = "Admin,Accountant")]
public class CashReconciliationController : ControllerBase
{
    private readonly ICashReconciliationService _service;

    public CashReconciliationController(ICashReconciliationService service)
    {
        _service = service;
    }

    [HttpGet("day")]
    public async Task<IActionResult> GetDay([FromQuery] DateTime date, CancellationToken ct)
        => Ok(await _service.GetDayAsync(date, ct));

    [HttpPost("day")]
    public async Task<IActionResult> SubmitDay([FromBody] SubmitCashReconciliationRequest request, CancellationToken ct)
    {
        var staffId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var staffName = User.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value
            ?? User.Identity?.Name
            ?? "Admin";
        var result = await _service.SubmitAsync(request.Date, request.CountedCashAmountVnd, request.Note, staffId, staffName, ct);
        return Ok(result);
    }
}
