using SoulPilates.SharedKernel;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;

namespace SoulPilates.Tests.TestHelpers;

/// <summary>
/// Silent stub for <see cref="IInvoiceService"/> so <see cref="SoulPilates.Services.PaymentService"/>
/// can be constructed in webhook + booking unit tests without spinning up the
/// full invoicing dependency graph (PDF renderer, email service, stock service,
/// referee-payout calculator). All operations are no-ops or return defaults;
/// individual tests can subclass and override behaviour where needed.
/// </summary>
public sealed class NoOpInvoiceService : IInvoiceService
{
    public Task<Invoice> CreateInvoiceAsync(Invoice invoice) => Task.FromResult(invoice);
    public Task<Invoice?> GetInvoiceByIdAsync(string id) => Task.FromResult<Invoice?>(null);
    public Task<IEnumerable<Invoice>> GetInvoicesByClientIdAsync(string clientId)
        => Task.FromResult(Enumerable.Empty<Invoice>());
    public Task<IReadOnlyList<RecentInvoiceDto>> GetRecentInvoicesAsync(int limit = 5)
        => Task.FromResult<IReadOnlyList<RecentInvoiceDto>>(Array.Empty<RecentInvoiceDto>());
    public Task<Payment> AddPaymentAsync(string invoiceId, Payment payment) => Task.FromResult(payment);
    public Task<InvoiceDetailDto> UpdatePaymentMethodAsync(string invoiceId, string paymentId, string newMethod, string? reason)
        => throw new NotSupportedException();
    public Task<byte[]> RenderReceiptPdfAsync(string invoiceId) => Task.FromResult(Array.Empty<byte>());
    public Task<PagedResult<InvoiceListDto>> ListInvoicesAsync(InvoiceListQuery query)
        => Task.FromResult(new PagedResult<InvoiceListDto>());
    public Task<InvoiceDetailDto?> GetInvoiceDetailAsync(string id) => Task.FromResult<InvoiceDetailDto?>(null);
    public Task<bool> VoidInvoiceAsync(string invoiceId, string reason) => Task.FromResult(true);
    public Task<object> RefundInvoiceAsync(string invoiceId, decimal amount, string refundMethod, string reason)
        => Task.FromResult<object>(new { });
}
