namespace SoulPilates.Modules.Accounting.Contracts;

/// <summary>
/// Wire DTO for the multi-month P&amp;L grid (P2-S11). The shape is
/// table-oriented (rows × columns) rather than entity-oriented because the
/// consumer is a single Astro page that renders the matrix verbatim and
/// optionally exports it to CSV — there's no second consumer that would
/// benefit from a more normalised shape.
///
/// <para>
/// All monetary values are decimals in VND (the studio's only operating
/// currency). The grid does not round; the UI renders rounded display values.
/// </para>
/// </summary>
public class PnlGridDto
{
    /// <summary>The first month included in the grid.</summary>
    public int StartYear { get; set; }
    public int StartMonth { get; set; }

    /// <summary>The last month included in the grid (inclusive).</summary>
    public int EndYear { get; set; }
    public int EndMonth { get; set; }

    /// <summary>Number of monthly columns (typically 12).</summary>
    public int Months { get; set; }

    /// <summary>
    /// Column header metadata, ordered chronologically (oldest → newest).
    /// Index in this list aligns with the index in every row's <see cref="PnlGridRow.Values"/>.
    /// </summary>
    public List<PnlGridColumn> Columns { get; set; } = new();

    /// <summary>Body rows, in display order. See <see cref="PnlGridRow.Group"/> for sectioning.</summary>
    public List<PnlGridRow> Rows { get; set; } = new();

    public DateTime GeneratedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>One monthly column header in the P&amp;L grid.</summary>
public class PnlGridColumn
{
    public int Year { get; set; }
    public int Month { get; set; }
    /// <summary>Display label, e.g. <c>"Mar 2026"</c>. Server-side localisation point if ever needed.</summary>
    public string Label { get; set; } = null!;
}

/// <summary>One row in the P&amp;L grid (e.g. <c>"Revenue"</c>, <c>"− Payroll"</c>, <c>"Owner: Santino"</c>).</summary>
public class PnlGridRow
{
    /// <summary>Stable machine key (e.g. <c>"revenue.total"</c>, <c>"owner.{staffId}"</c>) — used by the CSV exporter and for any future cross-row math.</summary>
    public string Key { get; set; } = null!;

    /// <summary>Human-readable label.</summary>
    public string Label { get; set; } = null!;

    /// <summary>
    /// Section grouping for visual styling. One of:
    /// <c>"REVENUE"</c>, <c>"REVENUE_BY_CATEGORY"</c>, <c>"REVENUE_BY_METHOD"</c>,
    /// <c>"COSTS"</c>, <c>"NET"</c>, <c>"ALLOCATION"</c>, <c>"OWNER"</c>.
    /// </summary>
    public string Group { get; set; } = null!;

    /// <summary>
    /// True when this row is a section subtotal that should be styled differently
    /// (bolder, divider above) — Total Net, Total Distributed, etc.
    /// </summary>
    public bool IsSubtotal { get; set; }

    /// <summary>
    /// Monthly values, indexed in lockstep with <see cref="PnlGridDto.Columns"/>.
    /// Length always equals <see cref="PnlGridDto.Months"/>; missing months are zero.
    /// </summary>
    public List<decimal> Values { get; set; } = new();

    /// <summary>Sum of <see cref="Values"/> — last column of the grid.</summary>
    public decimal Total { get; set; }
}
