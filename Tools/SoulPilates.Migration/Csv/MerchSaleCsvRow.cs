using CsvHelper.Configuration.Attributes;

namespace SoulPilates.Migration.Csv;

/// <summary>
/// One row of the studio's <c>Merchandise</c> sheet, exported as CSV.
/// Each row is a separate merchandise sale (grip socks, etc.).
/// All fields are nullable strings; the importer normalises and validates per-cell.
/// </summary>
public sealed class MerchSaleCsvRow
{
    [Name("Date")]
    public string? date { get; set; }

    [Name("Receipt ID")]
    public string? receipt_id { get; set; }

    [Name("Client ID")]
    public string? client_id { get; set; }

    [Name("Client Name")]
    public string? client_name { get; set; }

    [Name("Product")]
    public string? product { get; set; }

    [Name("Unit Price")]
    public string? unit_price { get; set; }

    [Name("Variant 1")]
    public string? variant_1 { get; set; }

    [Name("Variant 1 Qty")]
    public string? variant_1_qty { get; set; }

    [Name("Variant 2")]
    public string? variant_2 { get; set; }

    [Name("Variant 2 Qty")]
    public string? variant_2_qty { get; set; }

    [Name("Variant 3")]
    public string? variant_3 { get; set; }

    [Name("Variant 3 Qty")]
    public string? variant_3_qty { get; set; }

    [Name("Total Quantity")]
    public string? total_quantity { get; set; }

    [Name("Discount")]
    public string? discount { get; set; }

    [Name("Total Amount")]
    public string? total_amount { get; set; }

    [Name("Payment Method")]
    public string? payment_method { get; set; }
}
