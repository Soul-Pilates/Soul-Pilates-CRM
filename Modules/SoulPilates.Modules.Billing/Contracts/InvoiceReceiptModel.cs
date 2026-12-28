using System;
using System.Collections.Generic;

namespace SoulPilates.Modules.Billing.Contracts;

/// <summary>
/// Flat, denormalised view of an Invoice ready for receipt rendering.
/// Service composes this once from the Mongo collections so the document
/// template stays free of data-access concerns.
/// </summary>
public class InvoiceReceiptModel
{
    public string InvoiceNumber { get; set; } = null!;
    public DateTime IssueDate { get; set; }
    public string Status { get; set; } = "PAID";
    public string? Notes { get; set; }

    // Denormalised client info
    public string ClientName { get; set; } = "Walk-in Client";
    public string? ClientPhone { get; set; }
    public string? ClientEmail { get; set; }

    public List<InvoiceReceiptLine> Lines { get; set; } = new();
    public List<InvoiceReceiptPayment> Payments { get; set; } = new();

    public decimal TotalGross { get; set; }
    public decimal TotalDiscount { get; set; }
    public decimal TotalTax { get; set; }
    public decimal TotalNet { get; set; }

    /// <summary>Sum of payments recorded against this invoice.</summary>
    public decimal AmountReceived { get; set; }

    /// <summary>Outstanding balance the customer still owes (<c>TotalNet - AmountReceived</c>, floored at 0).</summary>
    public decimal AmountOwed { get; set; }

    /// <summary>Online processing surcharge (Stripe fee) collected from the customer. 0 for non-Stripe invoices.</summary>
    public decimal OnlineFeeAmount { get; set; }

    public string CurrencySymbol { get; set; } = "₫";
    public string StudioName { get; set; } = "Soul Pilates Da Nang";
    public string? StudioAddress { get; set; }
    public string? StudioContact { get; set; }
}

public class InvoiceReceiptLine
{
    public string Description { get; set; } = null!;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal LineDiscount { get; set; }
    public decimal LineTotal { get; set; }
}

public class InvoiceReceiptPayment
{
    public DateTime PaymentDate { get; set; }
    public decimal AmountPaid { get; set; }
    public string PaymentMethod { get; set; } = "CASH";
}
