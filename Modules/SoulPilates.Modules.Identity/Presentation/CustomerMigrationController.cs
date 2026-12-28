using SoulPilates.Modules.Identity.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SoulPilates.Modules.Identity.Presentation;

/// <summary>
/// Admin-only migration tooling. Sends "activate your account" invites to
/// existing clients so they can set a password on the new system.
/// </summary>
[ApiController]
[Route("api/customer-migration")]
[Authorize(Roles = "Admin,SuperAdmin,Owner")]
public class CustomerMigrationController : ControllerBase
{
    private readonly ICustomerAuthService _customerAuth;

    public CustomerMigrationController(ICustomerAuthService customerAuth)
    {
        _customerAuth = customerAuth;
    }

    /// <summary>
    /// Send activation invites. With no ClientId/Email this sweeps every client
    /// that has an email and no account yet. In email test mode all mail is
    /// redirected to the test address, so accounts are still created for real —
    /// pass a ClientId/Email to limit a test run to a single record.
    /// </summary>
    [HttpPost("send-invites")]
    public async Task<IActionResult> SendInvites([FromBody] SendInvitesRequest req)
    {
        var result = await _customerAuth.SendActivationInvitesAsync(req?.ClientId, req?.Email, req?.Resend ?? false);
        return Ok(new
        {
            created = result.Created,
            resent = result.Resent,
            skipped = result.Skipped,
            noEmail = result.NoEmail,
        });
    }
}
