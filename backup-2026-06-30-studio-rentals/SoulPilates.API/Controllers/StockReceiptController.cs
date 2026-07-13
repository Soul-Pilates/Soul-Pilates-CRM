using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;

namespace SoulPilates.API.Controllers;

[ApiController]
[Route("api/stock-receipts")]
[Authorize(Roles = "Admin")]
public class StockReceiptController : ControllerBase
{
    private readonly IStockReceiptService _receipts;

    public StockReceiptController(IStockReceiptService receipts)
    {
        _receipts = receipts;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll() =>
        Ok(await _receipts.GetAllAsync());

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(string id)
    {
        var r = await _receipts.GetByIdAsync(id);
        return r is null ? NotFound() : Ok(r);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] StockReceipt receipt)
    {
        try
        {
            var created = await _receipts.CreateAsync(receipt);
            return Ok(created);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }
}
