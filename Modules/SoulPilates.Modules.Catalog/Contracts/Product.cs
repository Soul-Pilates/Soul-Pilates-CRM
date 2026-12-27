using SoulPilates.SharedKernel;
using System.Collections.Generic;

namespace SoulPilates.Modules.Catalog.Contracts;

public class Product : BaseEntity
{
    public string Name { get; set; } = null!;

    /// <summary>
    /// The product discriminator. Active types: <c>PACKAGE</c>,
    /// <c>SINGLE_CLASS</c>, <c>MERCHANDISE</c>, <c>FREELANCE_PACKAGE</c>, and
    /// <c>FREELANCE_SINGLE</c>.
    /// </summary>
    public string Type { get; set; } = null!;
    public string FormatRestriction { get; set; } = "NONE"; // "GROUP", "PRIVATE", "MIXED", "NONE"
    public string? Description { get; set; }
    public string? IconKey { get; set; }

    public decimal BasePrice { get; set; }
    public decimal TaxRate { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Surfaces this product in the home page's "Featured Packages" strip. Only
    /// honoured for <see cref="Type"/> = <c>PACKAGE</c>; ignored for everything else.
    /// Defaults to <c>false</c> so existing products don't auto-promote into the new strip.
    /// </summary>
    public bool IsFeatured { get; set; } = false;

    /// <summary>
    /// Hides this product from the customer-facing online shop (package catalog /
    /// featured strip). Independent of <see cref="HiddenFromPos"/>. Defaults to
    /// <c>false</c> so existing documents stay visible after deserialization.
    /// </summary>
    public bool HiddenFromOnline { get; set; } = false;

    /// <summary>
    /// Hides this product from the in-store POS product grid. Independent of
    /// <see cref="HiddenFromOnline"/>. Defaults to <c>false</c> so existing
    /// documents stay visible after deserialization.
    /// </summary>
    public bool HiddenFromPos { get; set; } = false;

    /// <summary>
    /// Manual sort key for the POS product grid. Tiles are ordered ascending by
    /// this value, ties broken alphabetically by <see cref="Name"/>. Defaults to
    /// <c>0</c> so existing products keep a stable (name-sorted) order until an
    /// admin assigns explicit positions. Lower shows first.
    /// </summary>
    public int DisplayOrder { get; set; } = 0;

    // Package-specific fields.
    public int Credits { get; set; }

    /// <summary>
    /// Number of complimentary grip-sock pairs bundled with this package. Shown
    /// as an inclusion on the public pricing cards. 0 → no socks shown.
    /// </summary>
    public int FreeSocks { get; set; } = 0;

    /// <summary>
    /// When true, this package bundles one free private class (full-body
    /// assessment) — e.g. the 30-class group pack. Surfaced as a highlighted
    /// inclusion on the public pricing cards.
    /// </summary>
    public bool IncludesFreePrivateClass { get; set; } = false;

    /// <summary>
    /// Number of days a provisioned <see cref="ClientPackage"/> is valid for after
    /// activation. Set to <c>0</c> to create open-ended packages that never expire
    /// (<see cref="ClientPackage.ExpiryDate"/> will be <c>null</c>).
    /// </summary>
    public int ValidityDays { get; set; }
    public int MaxFreezeDays { get; set; }

    /// <summary>
    /// Bundle ("multi-pack") support for a MERCHANDISE product. When
    /// <see cref="PackSize"/> &gt; 1 and <see cref="PackPrice"/> &gt; 0, the POS
    /// offers a "pack" sale type alongside the single: the customer picks
    /// <see cref="PackSize"/> individual variants (any colour/size) that all
    /// deduct from this product's shared per-variant SKU stock, charged once at
    /// <see cref="PackPrice"/>. 0 → no pack option (single-only). Currently used
    /// for the grip-sock 3-pack; generic enough to reuse for future bundles.
    /// </summary>
    public decimal PackPrice { get; set; } = 0;
    public int PackSize { get; set; } = 0;

    // Merchandise-specific (flattened from MerchandiseSku).
    // Post-P3-S14 these three fields are LEGACY: the authoritative inventory
    // unit is now <see cref="MerchandiseSku"/> (one row per Colour/Size variant
    // with its own StockQuantity + ReorderThreshold). These flat fields are kept
    // populated by the importer + admin form for backward compatibility with the
    // P&L grid and any analytics surface that still reads them, but POS sales no
    // longer mutate Product.StockQuantity — they mutate the matching SKU.
    public int StockQuantity { get; set; }
    public string? Sku { get; set; }
    public List<string> Variants { get; set; } = new();
}
