using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SoulPilates.Core.Interfaces;

public interface IInvoiceService
{
    Task<Invoice> CreateInvoiceAsync(Invoice invoice);
    Task<Invoice?> GetInvoiceByIdAsync(string id);
    Task<IEnumerable<Invoice>> GetInvoicesByClientIdAsync(string clientId);
    Task<IReadOnlyList<RecentInvoiceDto>> GetRecentInvoicesAsync(int limit = 5);
    Task<Payment> AddPaymentAsync(string invoiceId, Payment payment);

    /// <summary>
    /// Build a PDF receipt for the given invoice. Throws <see cref="System.InvalidOperationException"/>
    /// if the invoice cannot be located.
    /// </summary>
    Task<byte[]> RenderReceiptPdfAsync(string invoiceId);

    /// <summary>Paginated, filterable invoice list for the admin table.</summary>
    Task<PagedResult<InvoiceListDto>> ListInvoicesAsync(InvoiceListQuery query);

    /// <summary>Full invoice detail with lines + payments for the detail drawer.</summary>
    Task<InvoiceDetailDto?> GetInvoiceDetailAsync(string id);

    /// <summary>
    /// Void an invoice. Sets status to "VOIDED", records reason. Cannot void PAID invoices
    /// unless they are first refunded (partial or full).
    /// </summary>
    Task<bool> VoidInvoiceAsync(string invoiceId, string reason);

    /// <summary>
    /// Refund an invoice. Creates a negative payment entry and updates status.
    /// Supports partial refunds. Requires a reason and refund method.
    /// </summary>
    Task<object> RefundInvoiceAsync(string invoiceId, decimal amount, string refundMethod, string reason);

    /// <summary>
    /// Corrects a payment's method after the fact (e.g. logged as CASH by mistake,
    /// actually BANK_TRANSFER). Updates the Payment row and re-syncs the invoice's
    /// denormalised PaymentMethod from its earliest payment, so revenue-by-method
    /// reporting (washout, analytics, Money Tracker) moves the amount to the right
    /// bucket on the next read — Payment rows are the real source of truth there.
    /// </summary>
    Task<InvoiceDetailDto> UpdatePaymentMethodAsync(string invoiceId, string paymentId, string newMethod, string? reason);
}

/// <summary>Lightweight DTO for the dashboard "Recent Invoices" widget.</summary>
public class RecentInvoiceDto
{
    public string Id { get; set; } = null!;
    public string InvoiceNumber { get; set; } = null!;
    public string ClientName { get; set; } = "Walk-in";
    public DateTime IssueDate { get; set; }
    public string ItemsSummary { get; set; } = "";
    public decimal TotalNet { get; set; }
    public string Status { get; set; } = "UNPAID";
}

