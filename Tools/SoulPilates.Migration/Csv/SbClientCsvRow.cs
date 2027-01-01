using CsvHelper.Configuration.Attributes;

namespace SoulPilates.Migration.Csv;

/// <summary>
/// One row of the SimplyBook <c>clients.csv</c> export.
/// Columns: Name, E-mail, Phone, Address
/// </summary>
public sealed class SbClientCsvRow
{
    [Name("Name")]
    public string? name { get; set; }

    [Name("E-mail")]
    public string? email { get; set; }

    [Name("Phone")]
    public string? phone { get; set; }

    [Name("Address")]
    public string? address { get; set; }
}
