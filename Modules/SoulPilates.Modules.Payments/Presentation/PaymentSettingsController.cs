using SoulPilates.Modules.Payments.Contracts;
using SoulPilates.Modules.Payments.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SoulPilates.Modules.Payments.Presentation;

[ApiController]
[Route("api/settings")]
[Authorize(Roles = "Admin")]
public sealed class PaymentSettingsController : ControllerBase
{
    [HttpGet("sepay"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> GetSePay([FromServices] ISePaySettings settings) => Ok(await settings.StatusAsync());

    [HttpPost("sepay/preview")]
    public IActionResult PreviewSePay([FromBody] SePayInput input)
    {
        try { return Ok(SePaySettings.Preview(input)); }
        catch (ArgumentException) { return BadRequest(); }
    }

    [HttpPost("sepay")]
    public async Task<IActionResult> SaveSePay([FromServices] ISePaySettings settings, [FromBody] SePayInput input,
        [FromServices] IAuditLogger audit)
    {
        try
        {
            var result = await settings.SaveAsync(input);
            await audit.LogAsync("SEPAY_SETTINGS", "SePaySettings", "merchant", after: new {
                input.Enabled, input.Bin, input.Gateway, input.Prefix, input.Sandbox, input.AutoReconcile,
                tokenChanged = !string.IsNullOrWhiteSpace(input.ApiToken), secretChanged = !string.IsNullOrWhiteSpace(input.Secret)
            });
            return Ok(result);
        }
        catch (ArgumentException) { return BadRequest(); }
        catch (InvalidOperationException ex) when (ex.Message == "SEPAY.PENDING")
        { return Conflict(new { message = ex.Message }); }
    }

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
