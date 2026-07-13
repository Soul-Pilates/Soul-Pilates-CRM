using CsvHelper.Configuration.Attributes;

namespace SoulPilates.Migration.Csv;

/// <summary>
/// One row of the studio's <c>Income Log</c> sheet, exported as CSV.
/// Each row is a single invoice line. Rows sharing the same Receipt ID
/// form a single Invoice document.
/// All fields are nullable strings; the importer normalises and validates per-cell.
/// </summary>
public sealed class IncomeCsvRow
{
    [Name("Receipt ID")]
    public string? receipt_id { get; set; }

    [Name("Client ID")]
    public string? client_id { get; set; }

    [Name("Client Name")]
    public string? client_name { get; set; }

    [Name("Date")]
    public string? date { get; set; }

    [Name("Product")]
    public string? product { get; set; }

    [Name("Type")]
    public string? type { get; set; }

    [Name("Qty")]
    public string? qty { get; set; }

    [Name("Unit Price")]
    public string? unit_price { get; set; }

    [Name("Discount")]
    public string? discount { get; set; }

    [Name("Subtotal")]
    public string? subtotal { get; set; }

    [Name("Tax Rate")]
    public string? tax_rate { get; set; }

    [Name("Tax")]
    public string? tax { get; set; }

    [Name("Total")]
    public string? total { get; set; }

    [Name("Payment Method")]
    public string? payment_method { get; set; }

    [Name("Referee")]
    public string? referee { get; set; }

    [Name("Notes")]
    public string? notes { get; set; }
}
