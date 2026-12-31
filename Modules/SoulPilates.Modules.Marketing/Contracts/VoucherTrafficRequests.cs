namespace SoulPilates.Modules.Marketing.Contracts;

public class SaveConfigRequest
{
    public List<VoucherLocation> Locations { get; set; } = new();
    public List<VoucherPromotion> Promotions { get; set; } = new();
}
