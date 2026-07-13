using QuestPDF.Drawing;
using QuestPDF.Infrastructure;
using SoulPilates.Core.Interfaces;

namespace SoulPilates.Services;

/// <summary>
/// QuestPDF-backed implementation of <see cref="IDocumentRenderer"/>.
/// Registered as a singleton; QuestPDF documents are stateless and the underlying
/// renderer is thread-safe so a single instance is sufficient.
/// </summary>
/// <remarks>
/// Soul Pilates qualifies for the QuestPDF Community License (annual revenue
/// under $1M USD). This must be re-evaluated if/when revenue thresholds change —
/// see the cross-cutting risk register in <c>plan-00-index.md</c>.
/// </remarks>
public class QuestPdfDocumentRenderer : IDocumentRenderer
{
    static QuestPdfDocumentRenderer()
    {
        // Set the licence once for the lifetime of the AppDomain.
        // Doing this in a static constructor guarantees it runs before any document is generated.
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public byte[] Render<TModel>(IRenderableDocument<TModel> document, TModel model)
        => document.Render(model);
}
