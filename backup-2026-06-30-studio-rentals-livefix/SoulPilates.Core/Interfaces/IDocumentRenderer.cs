namespace SoulPilates.Core.Interfaces;

/// <summary>
/// Cross-cutting PDF/document rendering boundary used by every receipt-,
/// payslip-, and payout-style export across the platform.
/// Phase 1 ships a QuestPDF-backed implementation; future renderers can be
/// substituted without altering the consuming services.
/// </summary>
public interface IDocumentRenderer
{
    /// <summary>
    /// Render the given <paramref name="document"/> with its <paramref name="model"/>
    /// and return the encoded bytes (typically <c>application/pdf</c>).
    /// </summary>
    byte[] Render<TModel>(IRenderableDocument<TModel> document, TModel model);
}
