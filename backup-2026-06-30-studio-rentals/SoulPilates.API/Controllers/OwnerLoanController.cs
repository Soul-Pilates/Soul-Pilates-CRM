using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;

namespace SoulPilates.API.Controllers;

[ApiController]
[Route("api/owner-loans")]
[Authorize(Roles = "Admin")]
public class OwnerLoanController : ControllerBase
{
    private readonly IOwnerLoanService _loans;

    public OwnerLoanController(IOwnerLoanService loans) => _loans = loans;

    [HttpGet]
    public async Task<IActionResult> List()
        => Ok(await _loans.ListAsync());

    [HttpGet("{id}")]
    public async Task<IActionResult> Get(string id)
    {
        var loan = await _loans.GetAsync(id);
        return loan is null ? NotFound() : Ok(loan);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] OwnerLoan loan)
    {
        try { return Ok(await _loans.CreateAsync(loan)); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpGet("{id}/payments")]
    public async Task<IActionResult> ListPayments(string id)
        => Ok(await _loans.ListPaymentsForLoanAsync(id));

    public class RecordPaymentRequest
    {
        public decimal Amount { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }
        public string Note { get; set; } = string.Empty;
    }

    [HttpPost("{id}/payments")]
    public async Task<IActionResult> RecordPayment(string id, [FromBody] RecordPaymentRequest req)
    {
        try
        {
            var updated = await _loans.RecordPaymentAsync(id, req.Amount, req.Year, req.Month, req.Note);
            return Ok(updated);
        }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }
}
