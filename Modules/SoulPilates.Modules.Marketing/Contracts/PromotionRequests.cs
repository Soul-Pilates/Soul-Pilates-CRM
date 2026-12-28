namespace SoulPilates.Modules.Marketing.Contracts;

public class PreviewRequest
{
    public string Code { get; set; } = string.Empty;
    public decimal SubtotalVnd { get; set; }
    public string[]? ProductTypes { get; set; }
    public string? ClientId { get; set; }
}

public class PromotionRedeemRequest
{
    public string PromotionId { get; set; } = null!;
    public string InvoiceId { get; set; } = null!;
    public string ClientId { get; set; } = null!;
    public decimal DiscountApplied { get; set; }
    public string? CodeSnapshot { get; set; }
}
