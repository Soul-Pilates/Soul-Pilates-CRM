using SoulPilates.Modules.Payments.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;

namespace SoulPilates.Modules.Payments.Presentation;

[ApiController]
[Route("api/package-purchase")]
public class PackagePurchaseController : ControllerBase
{
    private readonly IProductService _productService;
    private readonly IPayOsService _payOs;
    public PackagePurchaseController(IProductService products, IPayOsService payOs)
    {
        _productService = products;
        _payOs = payOs;
    }

    /// <summary>
    /// Featured-package strip data for the home page (Issue #4).
    /// </summary>
    [HttpGet("featured")]
    [AllowAnonymous]
    public async Task<IActionResult> Featured()
    {
        var products = await _productService.GetAllProductsAsync();

        // Drop-in reference prices per format, taken from the SINGLE_CLASS
        // products (e.g. "Single Group Class" 500k, "Single Private Class" 850k).
        // Used to show the drop-in price and compute each package's savings.
        decimal DropInFor(string? format)
        {
            var single = products.FirstOrDefault(p =>
                p.IsActive && p.Type == "SINGLE_CLASS" &&
                string.Equals(p.FormatRestriction, format, StringComparison.OrdinalIgnoreCase));
            return single?.BasePrice ?? 0m;
        }

        var featured = products
            .Where(p => p.IsActive && !p.HiddenFromOnline && p.IsFeatured && p.Type == "PACKAGE")
            .OrderBy(p => p.BasePrice)
            .Select(p =>
            {
                var perClass = p.Credits > 0 ? Math.Round(p.BasePrice / p.Credits) : p.BasePrice;
                var dropIn = DropInFor(p.FormatRestriction);
                var savePercent = (dropIn > 0 && perClass < dropIn)
                    ? (int)Math.Round((1 - (perClass / dropIn)) * 100)
                    : 0;
                return new
                {
                    id = p.Id,
                    name = p.Name,
                    description = p.Description,
                    formatRestriction = p.FormatRestriction,
                    basePrice = p.BasePrice,
                    credits = p.Credits,
                    validityDays = p.ValidityDays,
                    pricePerClass = perClass,
                    dropInPrice = dropIn,
                    savePercent,
                    freeSocks = p.FreeSocks,
                    includesFreePrivateClass = p.IncludesFreePrivateClass,
                };
            });
        return Ok(featured);
    }

    [HttpPost("checkout")]
    [Authorize(Roles = "Customer")]
    public async Task<IActionResult> Checkout([FromBody] CheckoutRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ProductId))
            return BadRequest(new { message = "productId is required." });

        var clientId = User.FindFirstValue("clientId");
        if (string.IsNullOrWhiteSpace(clientId))
            return Unauthorized(new { message = "Customer account not linked to a client." });

        var product = await _productService.GetProductByIdAsync(request.ProductId);
        if (product == null) return NotFound(new { message = "Package not found." });

        // Only PACKAGE products can go through the customer purchase flow.
        // MERCHANDISE must be sold via the POS.
        if (product.Type != "PACKAGE")
            return BadRequest(new { message = "Only PACKAGE products can be purchased through this flow." });
        if (!product.IsActive)
            return BadRequest(new { message = "This package is no longer available." });
        if (product.HiddenFromOnline)
            return BadRequest(new { message = "This package is no longer available." });
        if (product.BasePrice <= 0)
            return BadRequest(new { message = "Package has no purchasable price." });

        if (request.Card && request.Napas) return BadRequest();
        var channel = request.Napas ? CheckoutChannel.Napas : request.Card ? CheckoutChannel.Card : null;
        try { return Ok(await _payOs.PackageAsync(product, clientId, channel)); }
        catch (Exception) { return Conflict(new { message = "PAYMENT.CHECK_PACKAGE" }); }
    }
}
