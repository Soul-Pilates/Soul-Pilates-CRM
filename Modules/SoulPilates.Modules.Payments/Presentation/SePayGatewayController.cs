using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Modules.Payments.Contracts;

namespace SoulPilates.Modules.Payments.Presentation;

[ApiController, Authorize(Roles = "Admin"), Route("api/settings/sepay/card")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SePayGatewayController(ISePayGateway gateway) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get() => Ok(await gateway.StatusAsync());

    [HttpPost]
    public async Task<IActionResult> Save(GatewaySettings input) =>
        await gateway.ConfigureAsync(input) ? Ok(await gateway.StatusAsync()) : BadRequest();

    [AllowAnonymous, HttpPost("/api/payment/sepay/card/ipn"), RequestSizeLimit(65536)]
    public async Task<IActionResult> Receive([FromBody] GatewayNotification input, [FromServices] IGatewayNotifications handler)
    {
        if (!await gateway.AuthenticateAsync(Request.Headers["X-Secret-Key"].ToString())) return Unauthorized();
        if (input.Type is not ("ORDER_PAID" or "TRANSACTION_VOID") ||
            string.IsNullOrWhiteSpace(input.Transaction?.Id) || input.Order == null) return BadRequest();
        await handler.ReceiveGatewayAsync(input);
        return Ok(new { success = true });
    }
}
