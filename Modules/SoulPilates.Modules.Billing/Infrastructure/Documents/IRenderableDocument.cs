namespace SoulPilates.Modules.Billing.Infrastructure.Documents;

/// <summary>
/// Marker contract for a renderable document template.
/// Implementations encapsulate the visual composition of a single document type
/// (e.g. invoice receipt, payslip, payout export) keyed by a strongly-typed model.
/// Kept renderer-agnostic so the underlying PDF library can be swapped without
/// touching consumers.
/// </summary>
internal interface IRenderableDocument<TModel>
{
    /// <summary>
    /// Render this document for the supplied model into the given byte buffer.
    /// The implementation chooses the format (PDF, etc.) and produces a byte array
    /// suitable for streaming back to a client or attaching to an email.
    /// </summary>
    byte[] Render(TModel model);
}
