using SoulPilates.SharedKernel;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Marketing.Contracts;

/// <summary>
/// One voucher redemption recorded at POS — a customer arrived carrying a
/// promotional voucher from a partner location (e.g. Roots Cafe). Powers the
/// "voucher traffic by location" analytics. Separate from the discount-code
/// VoucherRedemption entity (that belongs to the voucher-batch system).
/// </summary>
public class VoucherTrafficLog : BaseEntity
{
    public string LocationKey { get; set; } = "";
    public string LocationName { get; set; } = "";
    public string PromotionKey { get; set; } = "";
    public string PromotionName { get; set; } = "";

    /// <summary>Set when the promotion gave grip socks — records the exact pair handed over.</summary>
    public bool GaveSocks { get; set; }
    [BsonRepresentation(MongoDB.Bson.BsonType.ObjectId)]
    public string? SocksSkuId { get; set; }
    public string? SocksColor { get; set; }
    public string? SocksSize { get; set; }

    /// <summary>Optional link to the customer + staff who recorded it.</summary>
    [BsonRepresentation(MongoDB.Bson.BsonType.ObjectId)]
    public string? ClientId { get; set; }
    public string? ClientName { get; set; }
    [BsonRepresentation(MongoDB.Bson.BsonType.ObjectId)]
    public string? RecordedByStaffId { get; set; }
}
