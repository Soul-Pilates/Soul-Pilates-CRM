using SoulPilates.SharedKernel;
using System;

namespace SoulPilates.Modules.Accounting.Contracts;

public class CapitalInvestment : BaseEntity
{
    public string AssetName { get; set; } = null!;
    public decimal PurchaseAmount { get; set; }
    public DateTime PurchaseDate { get; set; }

    public int DepreciationMonths { get; set; } = 36;
    public decimal MonthlyDepreciationAmount => PurchaseAmount / DepreciationMonths;

    /// <summary>
    /// True when this capital outlay was incurred BEFORE the studio opened (i.e.
    /// part of the founding investment the owners need to recover before the
    /// business is in net positive territory). False for everyday post-opening
    /// CapEx (replacement reformer, new mirrors, etc.).
    ///
    /// <para>
    /// Drives the Investment Payback widget on the admin dashboard (P2-S12):
    /// the "remaining to recover" headline only counts pre-opening rows; post-
    /// opening CapEx flows through monthly P&amp;L via depreciation instead.
    /// </para>
    ///
    /// <para>
    /// Existing rows imported before this field existed deserialise as <c>false</c>
    /// (Mongo's tolerant binding); owners must backfill any pre-opening rows
    /// once the slice ships. Documented in the slice walkthrough.
    /// </para>
    /// </summary>
    public bool IsPreOpening { get; set; }
}
