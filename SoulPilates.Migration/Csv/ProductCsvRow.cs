using CsvHelper.Configuration.Attributes;

namespace SoulPilates.Migration.Csv;

/// <summary>
/// One row of the studio's <c>Products</c> sheet, exported as CSV.
/// All fields nullable strings — the importer normalises and validates per-cell.
/// </summary>
public sealed class ProductCsvRow
{
    [Name("Product")]
    public string? product_name { get; set; }

    /// <summary>Sheet's free-form type label: Class / Package / Private / Rental / Freelance / Freelance1 / Merchandise.</summary>
    [Name("Type")]
    public string? sheet_type { get; set; }

    [Name("Default Unit Price")]
    public string? default_unit_price { get; set; }

    [Name("Tax Rate")]
    public string? tax_rate { get; set; }

    /// <summary>Sheet's free-form format-restriction label: Group / Private / Mixed / None.</summary>
    [Name("Private/Group")]
    public string? format_restriction { get; set; }

    /// <summary>Class credits in the package (PACKAGE rows only).</summary>
    public string? credits { get; set; }

    /// <summary>Days from purchase before the package expires; default 90.</summary>
    public string? validity_days { get; set; }

    /// <summary>Semicolon-separated colour / size variants (MERCHANDISE rows only).</summary>
    public string? variants { get; set; }

    public string? stock_quantity { get; set; }

    public string? sku { get; set; }

    /// <summary>
    /// Semicolon-separated headcount:price pairs (legacy freelance rows). Parsed by
    /// <see cref="ProductImportCommand.ParseFreelanceTiers"/> but no longer written to any entity
    /// field since V2 removed HeadcountPricingTiers from Product.
    /// </summary>
    public string? freelance_tiers { get; set; }
}
