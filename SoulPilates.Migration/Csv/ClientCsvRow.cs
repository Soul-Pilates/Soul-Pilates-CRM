using CsvHelper.Configuration.Attributes;

namespace SoulPilates.Migration.Csv;

/// <summary>
/// One row of the studio's <c>Clients</c> sheet, exported as CSV.
/// Property names are header-driven (case-insensitive) via CsvHelper's default
/// <see cref="HeaderPrefixExtensions"/>-style binding.
///
/// Field order matches the SOW spec (P1-S06 acceptance criteria). All fields
/// are nullable strings — the importer normalises and validates per-field
/// rather than relying on CsvHelper's strict typing, so a single bad cell
/// produces a row-level <c>MigrationIssue</c> instead of aborting the parse.
/// </summary>
public sealed class ClientCsvRow
{
    /// <summary>Stable sheet-row ID (e.g. "0001"). Used for idempotency keys and ghost-detection.</summary>
    [Name("Client ID")]
    public string? client_id { get; set; }

    [Name("Client Name")]
    public string? name { get; set; }

    [Name("Client Email")]
    public string? email { get; set; }

    /// <summary>Country dial code without the <c>+</c> (e.g. "84"). Concatenated with <c>phone</c> on import.</summary>
    [Name("Client Phone Country Code")]
    public string? phone_country_code { get; set; }

    /// <summary>Local phone number, possibly with separators or a leading zero. Normalised on import.</summary>
    [Name("Client Phone")]
    public string? phone { get; set; }

    /// <summary>Free-form sheet label like "WhatsApp" / "Zalo" / "Instagram"; mapped to <see cref="SoulPilates.Modules.Clients.Contracts.Client.ContactPlatform"/>.</summary>
    [Name("Contact Platform")]
    public string? contact_platform { get; set; }

    [Name("Country of Origin")]
    public string? country_of_origin { get; set; }

    [Name("Client Notes")]
    public string? notes { get; set; }

    /// <summary>Optional Instagram handle. Captured into <c>InternalNotes</c> for now (no dedicated field on entity).</summary>
    [Name("Instagram")]
    public string? instagram { get; set; }

    /// <summary>First visit / first entry date — flexible format.</summary>
    [Name("Date First Entry")]
    public string? first_entry_date { get; set; }

    /// <summary>Sheet's running total revenue per client (VND). Maps to <c>LifetimeValue</c>.</summary>
    [Name("Total Gross")]
    public string? total_gross { get; set; }
}
