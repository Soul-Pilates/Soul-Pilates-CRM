using CsvHelper.Configuration.Attributes;

namespace SoulPilates.Migration.Csv;

/// <summary>
/// One row of the SimplyBook <c>booking details.csv</c> export.
/// Each row is a single booking (class attendance).
/// </summary>
public sealed class SbBookingCsvRow
{
    [Name("Date")]
    public string? date { get; set; }

    [Name("Time")]
    public string? time { get; set; }

    [Name("Service")]
    public string? service { get; set; }

    [Name("Service provider")]
    public string? service_provider { get; set; }

    [Name("Code")]
    public string? code { get; set; }

    [Name("Client name")]
    public string? client_name { get; set; }

    [Name("Client email")]
    public string? client_email { get; set; }

    [Name("Client phone")]
    public string? client_phone { get; set; }

    [Name("Client address")]
    public string? client_address { get; set; }

    [Name("Comment")]
    public string? comment { get; set; }

    [Name("Record date")]
    public string? record_date { get; set; }

    [Name("Created by admin")]
    public string? created_by_admin { get; set; }

    [Name("Created by")]
    public string? created_by { get; set; }

    [Name("Is cancelled")]
    public string? is_cancelled { get; set; }

    [Name("Cancellation time")]
    public string? cancellation_time { get; set; }

    [Name("Cancellation type")]
    public string? cancellation_type { get; set; }
}
