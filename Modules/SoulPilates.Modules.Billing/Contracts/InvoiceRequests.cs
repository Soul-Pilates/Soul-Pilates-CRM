namespace SoulPilates.Modules.Billing.Contracts;

/// <summary>POS / API request DTO for <see cref="InvoiceController.Create"/>.</summary>
public class CreateInvoiceRequest
{
    public string ClientId { get; set; } = string.Empty;
    public List<CreateInvoiceLineRequest> Lines { get; set; } = new();
    public decimal? DiscountAmount { get; set; }
    public decimal? TaxAmount { get; set; }
    public DateTime? IssueDate { get; set; }
    public string? Notes { get; set; }
    /// <summary>Preferred field name (matches the entity).</summary>
    public string? RefereePartnerId { get; set; }
    /// <summary>Legacy alias kept for the POS, which historically sent this name.</summary>
    public string? RefereeClientId { get; set; }
}

public class CreateInvoiceLineRequest
{
    public string ProductId { get; set; } = string.Empty;
    public string? VariantId { get; set; }
    public string? Description { get; set; }
    public int Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }
    public decimal? LineDiscount { get; set; }
    /// <summary>Links this line to a specific booking (Attendance). Used for class drop-in sales at POS.</summary>
    public string? AttendanceId { get; set; }
    /// <summary>Links this line to a specific calendar session. Used for class drop-in sales at POS.</summary>
    public string? CalendarSessionId { get; set; }
}

public class AddPaymentRequest
{
    public decimal AmountPaid { get; set; }
    public DateTime? PaymentDate { get; set; }
    public string? PaymentMethod { get; set; }

    /// <summary>
    /// Optional split-tender lines. When supplied (≥1 line), <see cref="AmountPaid"/>
    /// is recorded as one Payment ledger row per line — validated to sum to
    /// <see cref="AmountPaid"/> — so an order paid across multiple methods credits
    /// each income stream its real share. Null/empty = a single payment via
    /// <see cref="PaymentMethod"/> (unchanged behaviour).
    /// </summary>
    public List<PaymentSplitLine>? PaymentSplits { get; set; }
}

public class VoidInvoiceRequest
{
    public string Reason { get; set; } = string.Empty;
}

public class RefundInvoiceRequest
{
    public decimal Amount { get; set; }
    /// <summary>
    /// How the refund is processed: "CASH", "BANK_TRANSFER", "STRIPE_MANUAL".
    /// For online payments, the actual Stripe refund must be done manually
    /// in the Stripe dashboard; this records the intent in the ledger.
    /// </summary>
    public string RefundMethod { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}

public sealed record UndoCashRequest(string Reason);

public class UpdatePaymentMethodRequest
{
    public string PaymentMethod { get; set; } = string.Empty;
    public string? Reason { get; set; }
}
