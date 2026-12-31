using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Catalog.Contracts;

/// <summary>
/// One physical restock event — typically a shipment from a vendor that
/// covers multiple SKUs in one delivery. Creating a <see cref="StockReceipt"/>
/// atomically increments <see cref="MerchandiseSku.StockQuantity"/> on each line's
/// target SKU, audit-trailing every inventory inflow.
/// </summary>
public class StockReceipt : BaseEntity
{
    public DateTime ReceiptDate { get; set; }

    /// <summary>Free-text vendor name (e.g. "Sock Supplier Co."). Optional.</summary>
    public string? VendorName { get; set; }

    /// <summary>Vendor's invoice / packing-slip reference for cross-reference.</summary>
    public string? ReferenceNumber { get; set; }

    /// <summary>Free-text notes ("damaged on arrival", "two boxes missing", etc.).</summary>
    public string? Notes { get; set; }

    public List<StockReceiptLine> Lines { get; set; } = new();
}

public class StockReceiptLine
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string MerchandiseSkuId { get; set; } = null!;

    /// <summary>Snapshot of the parent product id for fast list rendering.</summary>
    [BsonRepresentation(BsonType.ObjectId)]
    public string? ProductId { get; set; }

    /// <summary>Number of units received for this SKU. Must be > 0.</summary>
    public int QuantityIn { get; set; }

    /// <summary>Per-unit cost in VND (optional — for future COGS reporting).</summary>
    public decimal? UnitCostVnd { get; set; }
}
