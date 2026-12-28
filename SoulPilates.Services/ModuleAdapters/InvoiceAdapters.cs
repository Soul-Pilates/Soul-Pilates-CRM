using SoulPilates.Core.Interfaces;
using SoulPilates.Services.Documents;

namespace SoulPilates.Services;

internal sealed class ReceiptRenderer(IDocumentRenderer renderer) : IReceiptRenderer
{
    public byte[] Render(InvoiceReceiptModel model) => renderer.Render(new InvoiceReceiptDocument(), model);
}
