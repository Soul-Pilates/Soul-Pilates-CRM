namespace SoulPilates.Modules.Scheduling.Contracts;

public sealed class StudioRentalFinalizeResultDto
{
    public int Headcount { get; set; }
    public string BillingMode { get; set; } = "FIXED_FEE";
    public bool UsedCredits { get; set; }
    public bool RequiresCheckout { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? ClientId { get; set; }
    public string? ClientName { get; set; }
    public string? InvoiceId { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? InvoiceStatus { get; set; }
    public decimal ChargeAmount { get; set; }
    public decimal BalanceDue { get; set; }
}
