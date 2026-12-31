namespace SoulPilates.Modules.Reporting.Contracts;

/// <summary>
/// One row of the "Top Clients by revenue" analytics surface (SOW §15.2).
/// The frontend renders <strong>two</strong> side-by-side tables off a single
/// list of these DTOs: clients where <see cref="HasPackagePurchase"/> is
/// <c>true</c> populate the left "with-packages" table; the rest populate the
/// "without-packages" table on the right. This split is per the resolved
/// Q3-S03-2 decision: faithful to the SOW row text "with packages /
/// without packages" which reads as two separate top-10s.
/// </summary>
/// <remarks>
/// <para>
/// Anonymous (drop-in cash) invoices with <c>ClientId == null</c> are excluded
/// upstream &mdash; we have no human to rank.
/// </para>
/// </remarks>
public class TopClientDto
{
    /// <summary>Client's <c>BaseEntity.Id</c> as a string (24-char hex ObjectId).</summary>
    public string ClientId { get; set; } = string.Empty;

    public string FullName { get; set; } = string.Empty;

    /// <summary>Country of origin from the client record. Null for legacy rows.</summary>
    public string? Country { get; set; }

    /// <summary>Sum of <c>Invoice.TotalNet</c> for PAID invoices in window. VND.</summary>
    public decimal RevenueVnd { get; set; }

    /// <summary>Number of PAID invoices that contributed to <see cref="RevenueVnd"/>.</summary>
    public int InvoiceCount { get; set; }

    public DateTime FirstInvoiceDate { get; set; }
    public DateTime LastInvoiceDate { get; set; }

    /// <summary>
    /// True when at least one of the client's invoices in the window contains
    /// a line whose <c>Product.Type == "PACKAGE"</c>. Drives the with-/without-
    /// packages partition. <strong>One package buy = with-packages</strong>;
    /// the client may also have bought single classes in the same window.
    /// </summary>
    public bool HasPackagePurchase { get; set; }
}
