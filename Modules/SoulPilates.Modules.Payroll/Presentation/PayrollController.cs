using SoulPilates.Modules.Payroll.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace SoulPilates.Modules.Payroll.Presentation;

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Admin,Accountant")]
public class PayrollController : ControllerBase
{
    private readonly IPayrollService _payrollService;

    public PayrollController(IPayrollService payrollService)
    {
        _payrollService = payrollService;
    }

    /// <summary>
    /// Runs payroll for the given month/year. Commission tiers are read from the
    /// <c>Staff</c> entity now (P2-S09); contract CRUD endpoints have been removed —
    /// edit tiers via the staff form on the admin UI instead.
    /// </summary>
    [HttpPost("run")]
    public async Task<IActionResult> RunPayroll([FromQuery] int month, [FromQuery] int year)
    {
        var start = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddMonths(1).AddTicks(-1);
        var run = await _payrollService.CalculatePayrollAsync(start, end);
        return Ok(run.Results);
    }
}
