namespace SoulPilates.Modules.Marketing.Contracts;

public class VoucherRedeemRequest
{
    public string BatchId { get; set; } = null!;
    public string InvoiceId { get; set; } = null!;
    public string ClientId { get; set; } = null!;
    public decimal DiscountApplied { get; set; }
}
