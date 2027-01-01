namespace SoulPilates.Modules.Reporting.Contracts;

/// <summary>
/// One row of the country-distribution surface (P3-S05 / SOW §15.3 row
/// "Country distribution"). The endpoint returns the full ranked list
/// (descending by <see cref="ClientCount"/>); the frontend handles the
/// top-N + "Other" rollup so a future CSV export gets every country.
///
/// <para>
/// The "Unknown" sentinel is reserved for clients whose
/// <c>Client.CountryOfOrigin</c> is null, empty, or whitespace. It always
/// sorts last regardless of count — operators expect the eye to land on
/// real countries first, with unclassified rows clearly marked at the bottom.
/// </para>
///
/// <para>
/// Snapshot semantics: this surface ignores any date window. Country of
/// origin is a stable client attribute, not a transactional metric, so
/// filtering by month would mislead the operator.
/// </para>
/// </summary>
public class CountryDistributionDto
{
    /// <summary>
    /// Country name as stored on <see cref="Entities.Client.CountryOfOrigin"/>,
    /// or the literal <c>"Unknown"</c> for the rollup of null / empty /
    /// whitespace values.
    /// </summary>
    public string Country { get; set; } = string.Empty;

    /// <summary>Number of <c>Client</c> documents matching this country.</summary>
    public int ClientCount { get; set; }

    /// <summary>
    /// This country's share of the total client population, in <c>[0, 1]</c>.
    /// Shares across the full returned list sum to 1.0 (subject to rounding —
    /// shares are rounded to 4 decimal places). When the studio has zero
    /// clients the endpoint returns an empty list, not a list of zero-share
    /// rows.
    /// </summary>
    public decimal Share { get; set; }
}
