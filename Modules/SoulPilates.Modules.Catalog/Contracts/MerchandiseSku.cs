using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Catalog.Contracts;

/// <summary>
/// Per-variant stock unit for a merchandise <see cref="Product"/>.
/// Each row represents one sellable colour/size combination of a parent product
/// (e.g. "Grip Socks · Black · M"). This is the **authoritative inventory unit**;
/// the flat <c>Product.StockQuantity</c> / <c>Product.Sku</c> fields are retained
/// for legacy reads but are no longer the source of truth post-P3-S14.
/// </summary>
public class MerchandiseSku : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string ProductId { get; set; } = null!;

    /// <summary>Colour / family attribute (e.g. "Black", "Navy"). Free text.</summary>
    public string? VariantColor { get; set; }

    /// <summary>Size attribute (e.g. "S", "M", "L", "One-size"). Free text.</summary>
    public string? VariantSize { get; set; }

    /// <summary>
    /// Optional admin-typed SKU code (e.g. <c>SP-SOCKS-BLK-S</c>). Defaults to null
    /// so the studio can adopt SKU printing without retro-fitting historical rows.
    /// </summary>
    public string? Sku { get; set; }

    /// <summary>
    /// Current on-hand stock for this exact variant. Mutated via atomic
    /// filter-guarded <c>$inc</c> in <c>MerchandiseSkuService.TryDeductAsync</c>
    /// so concurrent POS sales can't oversell the last unit.
    /// </summary>
    public int StockQuantity { get; set; }

    /// <summary>
    /// When <see cref="StockQuantity"/> drops to or below this number, the admin
    /// merch list surfaces a "⚠ Reorder" pill on the parent product. 0 = no alert.
    /// </summary>
    /// <remarks>
    /// Field is stored on disk as <c>reorderAlertLevel</c> for backward-compat with
    /// any documents written by earlier dev experiments — the rename is API-side only.
    /// </remarks>
    [BsonElement("reorderAlertLevel")]
    public int ReorderThreshold { get; set; }
}
