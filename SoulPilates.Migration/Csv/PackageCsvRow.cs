using CsvHelper.Configuration.Attributes;

namespace SoulPilates.Migration.Csv;

/// <summary>
/// One row of the studio's <c>Packages</c> sheet, exported as CSV. Represents a
/// mid-flight client package (already-purchased, partially-used).
/// All fields are nullable strings; the importer normalises and validates per-cell.
/// </summary>
public sealed class PackageCsvRow
{
    /// <summary>Sheet's receipt identifier (one purchase → possibly many packages).</summary>
    [Name("Receipt ID")]
    public string? receipt_id { get; set; }

    /// <summary>Sheet's package identifier (unique within a receipt).</summary>
    [Name("Package ID")]
    public string? package_id { get; set; }

    /// <summary>Sheet's client_id, used to look up the imported <see cref="SoulPilates.Modules.Clients.Contracts.Client"/> via the migration log.</summary>
    [Name("Client ID")]
    public string? client_sheet_id { get; set; }

    /// <summary>The sheet's product name, e.g. "10 Group Class Pack". Used to look up the imported <see cref="SoulPilates.Modules.Catalog.Contracts.Product"/>.</summary>
    [Name("Package Type")]
    public string? package_type { get; set; }

    /// <summary>"Group" or "Private"; falls back to the product's <c>FormatRestriction</c>.</summary>
    [Name("Class Format")]
    public string? class_format { get; set; }

    [Name("Total Classes")]
    public string? total_classes { get; set; }

    [Name("Classes Used")]
    public string? classes_used { get; set; }

    [Name("Purchase Date")]
    public string? purchase_date { get; set; }

    [Name("Expiry Date")]
    public string? expiry_date { get; set; }

    /// <summary>Sheet's free-form status label: Active / Completed.</summary>
    [Name("Status")]
    public string? status { get; set; }
}
