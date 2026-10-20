using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.Interfaces;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace SoulPilates.API.Controllers;

/// <summary>
/// Admin-facing wallet surface. Powers the client-profile page's
/// &quot;Active Packages &amp; Wallet&quot; card, the freeze modal, and
/// the manual credit-adjustment modal.
///
/// <para>
/// Note: <see cref="IWalletService"/> has existed since P1 but was never
/// HTTP-exposed; the admin SPA wired calls against
/// <c>/api/wallet/client/{id}</c> assuming this controller existed. This is
/// the missing surface.
/// </para>
/// </summary>
[ApiController]
[Route("api/wallet")]
// Module-gated on "clients": Admin/Receptionist reach it via their role defaults;
// instructors granted the Clients page can view/manage client packages too.
[Authorize(Policy = "Module:clients")]
public class WalletController : ControllerBase
{
    private readonly IWalletService _walletService;
    private readonly IClientService _clientService;
    private readonly IEmailService _emailService;

    public WalletController(
        IWalletService walletService,
        IClientService clientService,
        IEmailService emailService)
    {
        _walletService = walletService;
        _clientService = clientService;
        _emailService = emailService;
    }

    /// <summary>
    /// All ACTIVE packages across every client — powers the Clients page
    /// "Packages" tab. Includes the client name so the UI can link back.
    /// </summary>
    [HttpGet("active-packages")]
    public async Task<IActionResult> GetAllActivePackages()
    {
        var packages = (await _walletService.GetAllActivePackagesAsync()).ToList();
        var names = (await _clientService.GetAllClientsAsync())
            .Where(c => c.Id != null)
            .ToDictionary(c => c.Id!, c => c.FullName);

        return Ok(packages.Select(p => new
        {
            id = p.Id,
            clientId = p.ClientId,
            clientName = (p.ClientId != null && names.TryGetValue(p.ClientId, out var n)) ? n : "Unknown",
            format = p.Format,
            totalCredits = p.TotalCredits,
            creditsRemaining = p.CreditsRemaining,
            activationDate = p.ActivationDate,
            expiryDate = p.ExpiryDate,
            status = p.Status,
            productName = $"{p.Format} package · {p.TotalCredits} credits",
        }));
    }

    /// <summary>
    /// All packages for a single client (active + historical), newest first.
    /// Returns a flat camelCase projection consumed by the admin
    /// client-profile wallet card.
    /// </summary>
    [HttpGet("client/{clientId}")]
    public async Task<IActionResult> GetForClient(string clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return BadRequest(new { message = "clientId is required." });

        var packages = await _walletService.GetAllPackagesForClientAsync(clientId);

        // Derive frozen state from the entity status + expiry; the legacy
        // wallet card UI consumes `isFrozen` + `frozenUntil` as scalar fields.
        // We treat status == "FROZEN" as authoritative and surface the
        // current ExpiryDate as `frozenUntil` (since FreezePackageAsync
        // extends the expiry by the freeze duration when a freeze is applied).
        return Ok(packages.Select(p => new
        {
            id = p.Id,
            clientId = p.ClientId,
            format = p.Format,
            totalCredits = p.TotalCredits,
            creditsUsed = p.CreditsUsed,
            creditsRemaining = p.CreditsRemaining,
            activationDate = p.ActivationDate,
            createdAt = p.CreatedAt,
            expiryDate = p.ExpiryDate,
            status = p.Status,
            isFrozen = string.Equals(p.Status, "FROZEN", StringComparison.OrdinalIgnoreCase),
            frozenUntil = string.Equals(p.Status, "FROZEN", StringComparison.OrdinalIgnoreCase)
                ? (DateTime?)p.ExpiryDate
                : null,
            // Display label — the package entity doesn't carry one today, so
            // we synthesise a sensible default from the format + credits.
            // Future P4-Sxx work can resolve the real product name via the
            // InvoiceLine → Product chain.
            productName = $"{p.Format} package · {p.TotalCredits} credits",
        }));
    }

    /// <summary>
    /// Apply a freeze hold to a single <see cref="SoulPilates.Core.Entities.ClientPackage"/>,
    /// extending its expiry by <paramref name="req.DaysToFreeze"/>.
    /// </summary>
    /// <summary>Per-package session/credit history for vetting a package's usage.</summary>
    [HttpGet("{packageId}/sessions")]
    public async Task<IActionResult> GetPackageSessions(string packageId)
    {
        var result = await _walletService.GetPackageSessionHistoryAsync(packageId);
        if (result == null) return NotFound();
        return Ok(result);
    }

    [HttpPost("{packageId}/freeze")]
    public async Task<IActionResult> Freeze(string packageId, [FromBody] FreezePackageRequest req)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return BadRequest(new { message = "packageId is required." });
        if (req.DaysToFreeze <= 0)
            return BadRequest(new { message = "daysToFreeze must be greater than zero." });
        if (req.DaysToFreeze > 365)
            return BadRequest(new { message = "daysToFreeze must be 365 or fewer." });

        try
        {
            await _walletService.FreezePackageAsync(
                packageId, req.FreezeStartDate ?? DateTime.UtcNow, req.DaysToFreeze, req.Reason);
            return Ok(new { success = true });
        }
        catch (Exception ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Manually adjust credits (+/-) on a specific package.
    /// Admin and Receptionist can perform this operation — every call is
    /// dual-logged to the <c>PackageLedgerLogs</c> collection (financial ledger)
    /// and the <c>AuditLogs</c> collection (governance trail).
    /// Optionally notifies the client by email when <c>sendNotification</c> is true.
    /// </summary>
    [HttpPost("{packageId}/adjust-credit")]
    public async Task<IActionResult> AdjustCredit(string packageId, [FromBody] AdjustCreditRequest req)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return BadRequest(new { message = "packageId is required." });
        if (req.Delta == 0)
            return BadRequest(new { message = "delta must be non-zero." });
        if (string.IsNullOrWhiteSpace(req.Reason))
            return BadRequest(new { message = "A reason is required for credit adjustments." });

        var ok = await _walletService.AdjustCreditAsync(packageId, req.Delta, req.Reason);
        if (!ok)
            return BadRequest(new { message = "Adjustment failed. Package not found, package is frozen/expired, or removal would exceed available credits." });

        // Optional notification — email failure must never roll back the
        // adjustment (same non-throwing contract as all other email dispatch
        // paths in this codebase). We await directly rather than Task.Run to
        // keep the call within the HTTP request scope — both _clientService
        // and _emailService are scoped and would be disposed after the
        // response completes.
        if (req.SendNotification && !string.IsNullOrWhiteSpace(req.ClientId))
        {
            try
            {
                var client = await _clientService.GetClientByIdAsync(req.ClientId);
                if (client != null && !string.IsNullOrWhiteSpace(client.Email))
                {
                    var direction = req.Delta > 0 ? "added to" : "removed from";
                    var absAmount = Math.Abs(req.Delta);
                    await _emailService.SendGenericAsync(
                        toEmail: client.Email,
                        subject: "Your Soul Pilates package credits have been updated",
                        heading: "Package Credit Update ✨",
                        bodyText: $"{absAmount} credit(s) have been {direction} your package by our team.\n\nReason: {req.Reason}\n\nIf you have any questions, please don't hesitate to contact us at the studio.");
                }
            }
            catch
            {
                // Non-throwing: notification failure never surfaces to the caller.
            }
        }

        return Ok(new { success = true });
    }

    /// <summary>
    /// Set, update, or remove the expiry date on a specific package.
    /// Passing <c>{ "newExpiry": null }</c> makes the package open-ended (never expires).
    /// The operation is idempotent: calling it again with the same date is a no-op
    /// at the data level but always writes an audit entry.
    /// </summary>
    [HttpPost("{packageId}/transfer")]
    public async Task<IActionResult> Transfer(string packageId, [FromBody] TransferPackageRequest req)
    {
        if (string.IsNullOrWhiteSpace(packageId) || string.IsNullOrWhiteSpace(req.TargetClientId))
            return BadRequest(new { message = "packageId and targetClientId are required." });
        var (error, result) = await _walletService.TransferUnusedCreditsAsync(packageId, req.TargetClientId, req.Reason ?? "");
        if (error != null) return BadRequest(new { message = error });
        return Ok(result);
    }

    [HttpPatch("{packageId}/expiry")]
    public async Task<IActionResult> SetExpiry(string packageId, [FromBody] SetExpiryRequest req)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return BadRequest(new { message = "packageId is required." });
        if (string.IsNullOrWhiteSpace(req.Reason))
            return BadRequest(new { message = "A reason is required." });

        var ok = await _walletService.SetPackageExpiryAsync(packageId, req.NewExpiry, req.Reason);
        if (!ok)
            return NotFound(new { message = "Package not found." });

        return Ok(new { success = true });
    }

    /// <summary>
    /// SPM-89 — directly grant a PACKAGE product to a client as a FREE COMP GRANT.
    /// Mints a <see cref="SoulPilates.Core.Entities.ClientPackage"/> from the chosen
    /// product's credits/validity. This is a comp grant: <strong>no invoice, payment,
    /// or revenue is created</strong>. The operation is audit-logged (governance trail)
    /// with the mandatory reason, mirroring the adjust-credit path.
    /// </summary>
    [HttpPost("client/{clientId}/grant-package")]
    public async Task<IActionResult> GrantPackage(string clientId, [FromBody] GrantPackageRequest req)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return BadRequest(new { message = "clientId is required." });
        if (string.IsNullOrWhiteSpace(req.ProductId))
            return BadRequest(new { message = "productId is required." });
        if (string.IsNullOrWhiteSpace(req.Reason))
            return BadRequest(new { message = "A reason is required for a comp package grant." });

        var pkg = await _walletService.GrantPackageAsync(clientId, req.ProductId, req.Reason);
        if (pkg == null)
            return BadRequest(new { message = "Grant failed. Product not found or is not a PACKAGE product." });

        return Ok(new { success = true, packageId = pkg.Id });
    }
}

/// <summary>
/// Request body for <see cref="WalletController.Freeze"/>.
/// Mirrors the field names the admin freeze modal already sends.
/// </summary>
public class FreezePackageRequest
{
    public DateTime? FreezeStartDate { get; set; }
    public int DaysToFreeze { get; set; }
    public string? Reason { get; set; }
}

/// <summary>
/// Request body for <see cref="WalletController.AdjustCredit"/>.
/// </summary>
public class AdjustCreditRequest
{
    /// <summary>Signed integer: positive adds credits, negative removes them.</summary>
    public int Delta { get; set; }

    /// <summary>Mandatory human-readable reason written to the ledger and audit log.</summary>
    public string? Reason { get; set; }

    /// <summary>
    /// The owning client's ID. Required when <see cref="SendNotification"/> is true
    /// so the controller can resolve the client's email address.
    /// </summary>
    public string? ClientId { get; set; }

    /// <summary>When true, the controller dispatches a notification email to the client.</summary>
    public bool SendNotification { get; set; } = false;
}

/// <summary>
/// Request body for <c>PATCH /api/wallet/{packageId}/expiry</c>.
/// </summary>
public class SetExpiryRequest
{
    /// <summary>
    /// The new expiry date in ISO-8601 (UTC). Set to <c>null</c> to remove the
    /// expiry date and make the package open-ended (never expires).
    /// </summary>
    public DateTime? NewExpiry { get; set; }

    /// <summary>Mandatory human-readable reason written to the audit log.</summary>
    public string? Reason { get; set; }
}

/// <summary>
/// Request body for <c>POST /api/wallet/client/{clientId}/grant-package</c> (SPM-89).
/// A directly-granted package is a FREE COMP GRANT — no invoice/payment is created.
/// </summary>
public class GrantPackageRequest
{
    /// <summary>The PACKAGE product to mint the wallet from.</summary>
    public string? ProductId { get; set; }

    /// <summary>Mandatory human-readable reason written to the audit log.</summary>
    public string? Reason { get; set; }
}

/// <summary>Request body for <c>POST /api/wallet/{packageId}/transfer</c>.</summary>
public class TransferPackageRequest
{
    public string? TargetClientId { get; set; }

    /// <summary>Mandatory human-readable reason written to the ledger + audit log.</summary>
    public string? Reason { get; set; }
}
