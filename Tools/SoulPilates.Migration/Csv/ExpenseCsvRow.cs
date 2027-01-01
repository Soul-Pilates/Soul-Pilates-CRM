using CsvHelper.Configuration.Attributes;

namespace SoulPilates.Migration.Csv;

/// <summary>
/// One row of the studio's <c>Expense Log</c> sheet, exported as CSV.
/// All fields are nullable strings — the importer normalises and validates per-cell
/// so a single bad value doesn't sink the whole batch.
/// </summary>
public sealed class ExpenseCsvRow
{
    /// <summary>Date the expense was incurred. Sheet uses mixed formats; importer accepts <c>M/d/yyyy</c> and <c>yyyy-MM-dd</c> first, then a fallback set.</summary>
    [Name("Date")]
    public string? date { get; set; }

    /// <summary>Free-form category string per P1-S04 (admin-editable list).</summary>
    [Name("Category")]
    public string? category { get; set; }

    [Name("Description")]
    public string? description { get; set; }

    /// <summary>VND amount (Total including tax). May contain commas / currency symbols / whitespace.</summary>
    [Name("Total")]
    public string? amount { get; set; }

    /// <summary>Sheet's "Type" column: CapEx / OpEx. Used to determine Expense.Type.</summary>
    [Name("Type")]
    public string? type { get; set; }

    /// <summary>Sheet's free-form frequency label: Monthly / Yearly / One-Time.</summary>
    [Name("Frequency")]
    public string? frequency { get; set; }

    /// <summary>Sheet's free-form payment-method label: Cash / Card / Bank / Other.</summary>
    [Name("Payment Method")]
    public string? payment_method { get; set; }

    /// <summary>Sheet's free-form paid-status label: Paid / Not Paid.</summary>
    [Name("Paid Status")]
    public string? paid_status { get; set; }

    /// <summary>VND outstanding amount; defaults to 0 if blank or unparseable.</summary>
    [Name("Outstanding")]
    public string? outstanding_amount { get; set; }

    /// <summary>Y/N flag — Y promotes the row's <see cref="SoulPilates.Modules.Accounting.Contracts.Expense.Type"/> to <c>COGS</c> (only honoured when <c>type</c> is not CapEx).</summary>
    [Name("Is COGS")]
    public string? is_cogs { get; set; }

    /// <summary>Who paid. Studio-staff names map to <c>PaidBy=STAFF</c> with that staff member as payee; everything else (or empty) defaults to <c>COMPANY</c>.</summary>
    [Name("Payee")]
    public string? payee { get; set; }

    /// <summary>Optional vendor name, captured to <see cref="SoulPilates.Modules.Accounting.Contracts.Expense.VendorName"/>.</summary>
    [Name("Vendor")]
    public string? vendor { get; set; }
}
