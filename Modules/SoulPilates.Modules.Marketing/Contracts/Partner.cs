using SoulPilates.SharedKernel;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Marketing.Contracts;

[BsonIgnoreExtraElements]
public class Partner : BaseEntity
{
    public string BusinessName { get; set; } = null!;
    [BsonElement("Name")]
    [BsonIgnoreIfNull]
    public string? LegacyName
    {
        get => null;
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && string.IsNullOrWhiteSpace(BusinessName))
                BusinessName = value;
        }
    }
    public string Type { get; set; } = "CAFE"; // "CAFE", "COWORKING", "FREELANCER", "INTERNAL_STAFF"
    public string? MapLink { get; set; }
    public string? ContactPerson { get; set; }
    public string Status { get; set; } = "ACTIVE"; // "ACTIVE", "INACTIVE"
    public string ReferralCode { get; set; } = null!;
    public decimal DiscountPercentage { get; set; } // legacy — voucher batches now handle discounts
    public string? Phone { get; set; }
    public string? Email { get; set; }

    /// <summary>
    /// When the partnership became active. Optional metadata (SOW A.11.1) for
    /// reporting partner tenure on the admin dashboard.
    /// </summary>
    public DateTime? ActiveSince { get; set; }

    // ── P2-S10: Referee commission engine ─────────────────────────────────

    /// <summary>
    /// Quantity-banded commission ladder applied to eligible invoice lines
    /// when this partner is set as the invoice's referee. Empty list ⇒ this
    /// partner earns 0% on referrals (same default as the staff <c>Tiers</c>).
    /// </summary>
    public List<PartnerCommissionTier> CommissionTiers { get; set; } = new();

    /// <summary>
    /// Product <c>Type</c> values that participate in referee commissions for
    /// this partner. Defaults to <c>["PACKAGE"]</c>.
    /// Active types: <c>PACKAGE</c>, <c>CLASS</c> (blueprint-sourced),
    /// and <c>MERCHANDISE</c>.
    /// </summary>
    public List<string> EligibleProductTypes { get; set; } = new() { "PACKAGE" };
}
