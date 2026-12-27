using System.Collections.Generic;

namespace SoulPilates.Modules.Administration.Contracts;

/// <summary>
/// A physical-voucher distribution location (e.g. "Roots Cafe") where the studio
/// leaves promotional vouchers. Embedded on <see cref="GlobalSettings.VoucherLocations"/>.
/// </summary>
[MongoDB.Bson.Serialization.Attributes.BsonIgnoreExtraElements]
public class VoucherLocation
{
    public string Key { get; set; } = "";   // stable slug
    public string Name { get; set; } = "";   // display, e.g. "Roots Cafe"
    public bool Active { get; set; } = true;
}

/// <summary>
/// A voucher incentive/promotion (e.g. "Free Socks"). When <see cref="GivesSocks"/>
/// is true the POS voucher flow asks for the sock size + colour and deducts a pair
/// from grip-sock stock. Embedded on <see cref="GlobalSettings.VoucherPromotions"/>.
/// </summary>
[MongoDB.Bson.Serialization.Attributes.BsonIgnoreExtraElements]
public class VoucherPromotion
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";   // e.g. "Free Socks Promotion"
    public bool GivesSocks { get; set; } = false;
    public bool Active { get; set; } = true;
}
