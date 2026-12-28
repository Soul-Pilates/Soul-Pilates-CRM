namespace SoulPilates.Modules.Marketing.Contracts;

public class SaveOffersRequest
{
    public bool PopupEnabled { get; set; }
    public List<PromoOffer> Offers { get; set; } = new();
}
