namespace SoulPilates.Modules.Billing.Infrastructure.Documents;

/// <summary>
/// Renders billing documents using the configured PDF implementation.
/// </summary>
internal interface IDocumentRenderer
{
    /// <summary>
    /// Render the given <paramref name="document"/> with its <paramref name="model"/>
    /// and return the encoded bytes (typically <c>application/pdf</c>).
    /// </summary>
    byte[] Render<TModel>(IRenderableDocument<TModel> document, TModel model);
}
