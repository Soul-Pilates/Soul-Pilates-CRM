namespace SoulPilates.Modules.Accounting.Contracts;

public sealed class SetMonthlySalaryRequest
{
    public string StaffId { get; set; } = "";
    public int Year { get; set; }
    public int Month { get; set; }
    public decimal Amount { get; set; }
}

public class SettleRequest
{
    public string StaffName { get; set; } = null!;
    public List<string> ExpenseIds { get; set; } = new();
    public int Year { get; set; }
    public int Month { get; set; }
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

public class SetLockRequest { public bool Locked { get; set; } }

public class RecordPaymentRequest
{
    public decimal Amount { get; set; }
    public int Year { get; set; }
    public int Month { get; set; }
    public string Note { get; set; } = string.Empty;
}
