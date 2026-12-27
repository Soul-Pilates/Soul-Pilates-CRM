using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.Interfaces;

namespace SoulPilates.API.Controllers;

[ApiController]
[Route("api/settings")]
[Authorize(Roles = "Admin")]
public sealed class PayOsSettingsController : ControllerBase
{
    [HttpGet("payos-keys")]
    public async Task<IActionResult> PayOsKeys([FromServices] IPayOsGateway gateway) => Ok(await gateway.StatusAsync());

    [HttpPost("payos-keys")]
    public async Task<IActionResult> PayOsKeys([FromServices] IPayOsGateway gateway, [FromBody] PayOsOptions options,
        [FromServices] IAuditLogger audit)
    {
        try
        {
            var result = await gateway.ConfigureAsync(options);
            await audit.LogAsync("PAYOS_SETTINGS", "PayOsSettings", "merchant", after: result);
            return Ok(result);
        }
        catch (ArgumentException) { return BadRequest(new { message = "PAYOS.INVALID_SETTINGS" }); }
    }
}
