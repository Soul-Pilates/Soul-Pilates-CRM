using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Exceptions;
using SoulPilates.Core.Interfaces;
using System.Threading.Tasks;

namespace SoulPilates.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Admin,Accountant")]
public class AccountingController : ControllerBase
{
    private readonly IAccountingService _accountingService;
    private readonly IFundPoolService _fundPoolService;

    public AccountingController(IAccountingService accountingService, IFundPoolService fundPoolService)
    {
        _accountingService = accountingService;
        _fundPoolService = fundPoolService;
    }

    [HttpPost("expense")]
    public async Task<IActionResult> LogExpense([FromBody] Expense expense)
    {
        try
        {
            var result = await _accountingService.LogExpenseAsync(expense);
            return Ok(result);
        }
        catch (LockedWashoutException ex)
        {
            // P5 financial-integrity: the month the expense lives in is locked.
            return Conflict(new { message = ex.Message, year = ex.Year, month = ex.Month });
        }
    }

    /// <summary>Edit an existing expense, including moving its date (late-logged expenses).</summary>
    [HttpPut("expense/{id}")]
    public async Task<IActionResult> UpdateExpense(string id, [FromBody] Expense expense)
    {
        try
        {
            var result = await _accountingService.UpdateExpenseAsync(id, expense);
            return Ok(result);
        }
        catch (LockedWashoutException ex)
        {
            return Conflict(new { message = ex.Message, year = ex.Year, month = ex.Month });
        }
        catch (InvalidOperationException ex)
        {
            return NotFound(new { message = ex.Message });
        }
    }

    [HttpGet("expense")]
    public async Task<IActionResult> GetExpenses([FromQuery] int month, [FromQuery] int year)
    {
        var list = await _accountingService.GetExpensesAsync(month, year);
        return Ok(list);
    }

    /// <summary>All active staff with their salary for a month (Monthly Salaries editor).</summary>
    [HttpGet("monthly-salaries")]
    public async Task<IActionResult> GetMonthlySalaries([FromQuery] int year, [FromQuery] int month)
        => Ok(await _accountingService.GetMonthlySalariesAsync(year, month));

    /// <summary>Set one staff member's salary for a month (0 clears it).</summary>
    [HttpPost("monthly-salaries")]
    public async Task<IActionResult> SetMonthlySalary([FromBody] SetMonthlySalaryRequest req)
    {
        if (req is null || string.IsNullOrWhiteSpace(req.StaffId))
            return BadRequest(new { message = "staffId is required." });
        try
        {
            await _accountingService.SetMonthlySalaryAsync(req.StaffId, req.Year, req.Month, req.Amount);
            return Ok(new { ok = true });
        }
        catch (LockedWashoutException ex)
        {
            return Conflict(new { message = ex.Message, year = ex.Year, month = ex.Month });
        }
    }

    /// <summary>Marks an expense as paid (vendor-side) and zeroes its outstanding amount.</summary>
    [HttpPost("expense/{id}/mark-paid")]
    public async Task<IActionResult> MarkExpensePaid(string id)
    {
        try
        {
            var result = await _accountingService.MarkExpensePaidAsync(id);
            return Ok(result);
        }
        catch (LockedWashoutException ex)
        {
            return Conflict(new { message = ex.Message, year = ex.Year, month = ex.Month });
        }
        catch (InvalidOperationException ex)
        {
            return NotFound(new { message = ex.Message });
        }
    }

    [HttpPost("washout")]
    public async Task<IActionResult> ComputeWashout([FromQuery] int month, [FromQuery] int year)
    {
        try
        {
            var result = await _accountingService.ComputeMonthlyWashoutAsync(month, year);
            return Ok(result);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("locked", StringComparison.OrdinalIgnoreCase))
        {
            // P2-S07 lock contract: locked months refuse to recompute.
            return Conflict(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Returns the per-owner distribution rows for a given month. Read by the
    /// Washout view (P2-S07).
    /// </summary>
    [HttpGet("washout/{year:int}/{month:int}/distributions")]
    public async Task<IActionResult> GetDistributions(int year, int month)
    {
        var list = await _accountingService.ListOwnerDistributionsAsync(month, year);
        return Ok(list);
    }

    // ── P2-S05: Reimbursement workflow ────────────────────────────────────

    /// <summary>List unsettled reimbursements for a single staff member (Settle modal source).</summary>
    [HttpGet("reimbursements")]
    public async Task<IActionResult> GetOutstandingReimbursements([FromQuery] string staffName)
    {
        var list = await _accountingService.GetOutstandingReimbursementsAsync(staffName);
        return Ok(list);
    }

    /// <summary>Aggregated per-staff outstanding totals — populates the Expenses-page summary card.</summary>
    [HttpGet("reimbursements/summary")]
    public async Task<IActionResult> GetOutstandingReimbursementsSummary()
    {
        var summary = await _accountingService.GetOutstandingReimbursementsSummaryAsync();
        return Ok(summary);
    }

    public class SettleRequest
    {
        public string StaffName { get; set; } = null!;
        public List<string> ExpenseIds { get; set; } = new();
        public int Year { get; set; }
        public int Month { get; set; }
    }

    /// <summary>Settle a batch of reimbursements into a (Year, Month) washout.</summary>
    [HttpPost("reimbursements/settle")]
    public async Task<IActionResult> SettleReimbursements([FromBody] SettleRequest req)
    {
        try
        {
            // SettledByUserId: prefer NameIdentifier (JWT 'sub'); fall back to Name.
            var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                       ?? User.Identity?.Name
                       ?? "system";
            var batch = await _accountingService.SettleReimbursementsAsync(
                req.StaffName, req.ExpenseIds ?? new(), req.Year, req.Month, userId);
            return Ok(batch);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>List staff payables for a given month (non-owner half of the Washout view).</summary>
    [HttpGet("staff-payables/{year:int}/{month:int}")]
    public async Task<IActionResult> GetStaffPayables(int year, int month)
    {
        var list = await _accountingService.ListStaffPayablesAsync(month, year);
        return Ok(list);
    }

    // ── P2-S06: Bonus / ad-hoc payout ────────────────────────────

    /// <summary>List bonuses for a given month.</summary>
    [HttpGet("bonuses/{year:int}/{month:int}")]
    public async Task<IActionResult> GetBonuses(int year, int month)
    {
        var list = await _accountingService.ListBonusesByMonthAsync(month, year);
        return Ok(list);
    }

    public class RecordBonusRequest
    {
        public string? RecipientStaffId { get; set; }
        public string RecipientStaffName { get; set; } = null!;
        public int Year { get; set; }
        public int Month { get; set; }
        public decimal Amount { get; set; }
        public string? Reason { get; set; }
    }

    /// <summary>Record a one-off ad-hoc bonus. AuthorisedBy is taken from the JWT.</summary>
    [HttpPost("bonuses")]
    public async Task<IActionResult> RecordBonus([FromBody] RecordBonusRequest req)
    {
        try
        {
            var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                       ?? User.Identity?.Name
                       ?? "system";
            var bonus = await _accountingService.RecordBonusAsync(new Bonus
            {
                RecipientStaffId = req.RecipientStaffId,
                RecipientStaffName = req.RecipientStaffName,
                Year = req.Year,
                Month = req.Month,
                Amount = req.Amount,
                Reason = req.Reason,
                AuthorisedByUserId = userId,
            });
            return Ok(bonus);
        }
        catch (LockedWashoutException ex)
        {
            return Conflict(new { message = ex.Message, year = ex.Year, month = ex.Month });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>Mark a bonus paid (admin acknowledgement after payout).</summary>
    [HttpPost("bonuses/{id}/mark-paid")]
    public async Task<IActionResult> MarkBonusPaid(string id)
    {
        try
        {
            var bonus = await _accountingService.MarkBonusPaidAsync(id);
            return Ok(bonus);
        }
        catch (InvalidOperationException ex)
        {
            return NotFound(new { message = ex.Message });
        }
    }

    /// <summary>Delete a bonus (typo correction). Next washout recompute clears the credit.</summary>
    [HttpDelete("bonuses/{id}")]
    public async Task<IActionResult> DeleteBonus(string id)
    {
        try
        {
            await _accountingService.DeleteBonusAsync(id);
            return NoContent();
        }
        catch (InvalidOperationException ex)
        {
            return NotFound(new { message = ex.Message });
        }
    }

    // ── P2-S07: Total Payable per Payee view ───────────────────────

    /// <summary>Single-call roll-up for the Washout page (washout + distributions + payables + outstanding loans).</summary>
    [HttpGet("washout/{year:int}/{month:int}/summary")]
    public async Task<IActionResult> GetWashoutSummary(int year, int month)
    {
        var summary = await _accountingService.GetWashoutSummaryAsync(month, year);
        return Ok(summary);
    }

    public class SetLockRequest { public bool Locked { get; set; } }

    /// <summary>Lock or unlock a month. 404 when no washout has been computed yet.</summary>
    [HttpPost("washout/{year:int}/{month:int}/lock")]
    public async Task<IActionResult> SetLock(int year, int month, [FromBody] SetLockRequest req)
    {
        var result = await _accountingService.SetWashoutLockAsync(month, year, req.Locked);
        if (result is null)
            return NotFound(new { message = "No washout exists for this month yet." });
        return Ok(result);
    }

    /// <summary>Mark an OwnerDistribution as paid.</summary>
    [HttpPost("distributions/{id}/mark-paid")]
    public async Task<IActionResult> MarkDistributionPaid(string id)
    {
        try
        {
            var result = await _accountingService.MarkOwnerDistributionPaidAsync(id);
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            return NotFound(new { message = ex.Message });
        }
    }

    /// <summary>Mark a StaffPayable as paid.</summary>
    [HttpPost("staff-payables/{id}/mark-paid")]
    public async Task<IActionResult> MarkStaffPayablePaid(string id)
    {
        try
        {
            var result = await _accountingService.MarkStaffPayablePaidAsync(id);
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            return NotFound(new { message = ex.Message });
        }
    }

    // ── P2-S10: Referee commission engine ──────────────────────────

    /// <summary>List partner payables for a given month (Washout view's "Partner payouts" section).</summary>
    [HttpGet("partner-payables/{year:int}/{month:int}")]
    public async Task<IActionResult> GetPartnerPayables(int year, int month)
    {
        var list = await _accountingService.ListPartnerPayablesAsync(month, year);
        return Ok(list);
    }

    /// <summary>Mark a PartnerPayable as paid.</summary>
    [HttpPost("partner-payables/{id}/mark-paid")]
    public async Task<IActionResult> MarkPartnerPayablePaid(string id)
    {
        try
        {
            var result = await _accountingService.MarkPartnerPayablePaidAsync(id);
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            return NotFound(new { message = ex.Message });
        }
    }

    /// <summary>Drill-down: source <c>RefereePayout</c> rows for a partner in a given month.</summary>
    [HttpGet("partners/{partnerId}/payouts/{year:int}/{month:int}")]
    public async Task<IActionResult> GetRefereePayouts(string partnerId, int year, int month)
    {
        var list = await _accountingService.ListRefereePayoutsAsync(partnerId, month, year);
        return Ok(list);
    }

    // ── P2-S11: Multi-month P&L grid ───────────────────────────────────

    /// <summary>
    /// Returns a multi-month P&amp;L matrix ending at (<paramref name="endYear"/>, <paramref name="endMonth"/>)
    /// inclusive. Defaults to the trailing 12 months. Read by <c>admin/pnl.astro</c>.
    /// </summary>
    [HttpGet("pnl-grid")]
    public async Task<IActionResult> GetPnlGrid(
        [FromQuery] int endYear,
        [FromQuery] int endMonth,
        [FromQuery] int months = 12)
    {
        try
        {
            var result = await _accountingService.GetPnlGridAsync(endYear, endMonth, months);
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }
    // ── P2-S12: Live Investment Payback widget ─────────────────────────

    /// <summary>
    /// Returns the dashboard's Investment Payback summary (initial investment,
    /// cumulative net profit, remaining-to-recover, payback %). Read by
    /// <c>admin/index.astro</c> on mount.
    /// </summary>
    [HttpGet("payback-summary")]
    public async Task<IActionResult> GetPaybackSummary()
    {
        var result = await _accountingService.GetPaybackSummaryAsync();
        return Ok(result);
    }

    // ── Fund Pool Balances ──────────────────────────────────────────────

    /// <summary>
    /// Returns the current balance for both the Marketing and Savings reserve
    /// pools. Balances are ledger-derived: Σ(washout allocations) minus
    /// Σ(pool-tagged expenses). Read by the Expenses page pool widget and
    /// the Washout view allocation annotations.
    /// </summary>
    [HttpGet("fund-pools")]
    public async Task<IActionResult> GetPoolBalances()
    {
        var result = await _fundPoolService.GetPoolBalancesAsync();
        return Ok(result);
    }

    /// <summary>
    /// Returns the month-by-month ledger for a specific pool showing each
    /// allocation credit and expense debit with running balances. Used by
    /// the Fund Accounts detail/audit view.
    /// </summary>
    [HttpGet("fund-pools/{poolType}/ledger")]
    public async Task<IActionResult> GetPoolLedger(string poolType)
    {
        try
        {
            var result = await _fundPoolService.GetPoolLedgerAsync(poolType);
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }
}

public sealed class SetMonthlySalaryRequest
{
    public string StaffId { get; set; } = "";
    public int Year { get; set; }
    public int Month { get; set; }
    public decimal Amount { get; set; }
}
