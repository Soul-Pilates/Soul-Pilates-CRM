namespace SoulPilates.Modules.Billing.Contracts;

// ━━ Invoice List DTOs ━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━

/// <summary>Query parameters for the paginated invoice list endpoint.</summary>
public class InvoiceListQuery
{
    public int Page { get; set; } = 1;
    public int Limit { get; set; } = 25;
    public string? Status { get; set; }
    public string? ClientId { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public string? Search { get; set; }
    public bool? HasBookingLink { get; set; }
    public string Sort { get; set; } = "issueDate";
    public string Order { get; set; } = "desc";
}

/// <summary>Lightweight row DTO for the admin invoices list table.</summary>
public class InvoiceListDto
{
    public string Id { get; set; } = null!;
    public string InvoiceNumber { get; set; } = null!;
    public string ClientId { get; set; } = null!;
    public string ClientName { get; set; } = "Walk-in";
    public DateTime IssueDate { get; set; }
    public string Status { get; set; } = "PENDING";
    public decimal Subtotal { get; set; }
    public decimal TotalDiscount { get; set; }
    public decimal TotalNet { get; set; }
    public decimal TotalPaid { get; set; }
    public decimal BalanceDue { get; set; }
    public string? PaymentMethod { get; set; }
    public string ItemsSummary { get; set; } = "";
    public int LineCount { get; set; }
    public string? Notes { get; set; }
    /// <summary>Online processing surcharge (Stripe fee) collected from the customer. 0 for non-Stripe invoices.</summary>
    public decimal OnlineFeeAmount { get; set; }
    // Booking link (from first InvoiceLine that has an AttendanceId)
    public string? LinkedAttendanceId { get; set; }
    public string? LinkedSessionId { get; set; }
}

/// <summary>Full invoice detail DTO including lines and payments.</summary>
public class InvoiceDetailDto
{
    public bool IsOnlineDeposit { get; set; }
    public string Id { get; set; } = null!;
    public string InvoiceNumber { get; set; } = null!;
    public string ClientId { get; set; } = null!;
    public string ClientName { get; set; } = "Walk-in";
    public DateTime IssueDate { get; set; }
    public string Status { get; set; } = "UNPAID";
    public decimal TotalGross { get; set; }
    public decimal TotalDiscount { get; set; }
    public decimal TotalTax { get; set; }
    public decimal TotalNet { get; set; }
    public decimal TotalPaid { get; set; }
    public decimal BalanceDue { get; set; }
    public string? Notes { get; set; }
    /// <summary>Top-level payment method stamped at settlement. "CREDIT" for package invoices.</summary>
    public string? PaymentMethod { get; set; }
    /// <summary>Online processing surcharge (Stripe fee) collected from the customer. 0 for non-Stripe invoices.</summary>
    public decimal OnlineFeeAmount { get; set; }
    public List<InvoiceLineDetailDto> Lines { get; set; } = new();
    public List<InvoicePaymentDto> Payments { get; set; } = new();
}

public class InvoiceLineDetailDto
{
    public string? ProductId { get; set; }
    public string ProductName { get; set; } = "Item";
    public string? VariantId { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal LineDiscount { get; set; }
    public decimal LineTotal { get; set; }
    public string? AttendanceId { get; set; }
    public string? CalendarSessionId { get; set; }
    public string? ProductTypeSnapshot { get; set; }
}

public class InvoicePaymentDto
{
    public string? SePayCode { get; set; }
    public string? PaymentPurpose { get; set; }
    public string? BankReference { get; set; }
    public bool CanUndoCashBalance { get; set; }
    public bool IsReversed { get; set; }
    public string? ReversesPaymentId { get; set; }
    public string? ReversalReason { get; set; }
    public string Id { get; set; } = null!;
    public DateTime PaymentDate { get; set; }
    public decimal AmountPaid { get; set; }
    public string PaymentMethod { get; set; } = "CASH";
}
