using SoulPilates.Modules.Billing.Contracts;

namespace SoulPilates.Modules.Billing.Infrastructure.Documents;

internal sealed class ReceiptRenderer(IDocumentRenderer renderer) : IReceiptRenderer
{
    public byte[] Render(InvoiceReceiptModel model) => renderer.Render(new InvoiceReceiptDocument(), model);
}
