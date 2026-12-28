namespace SoulPilates.Modules.Billing.Contracts;

/// <summary>
/// Thrown when a merchandise sale can't be honoured because at least one
/// <see cref="Entities.MerchandiseSku"/> doesn't have enough on-hand stock.
/// The API surface (<c>InvoiceController</c>) maps this to <c>HTTP 409 Conflict</c>
/// so the POS can keep the cart intact and let the receptionist either remove
/// the line or wait for a restock.
///
/// <para>
/// <b>Lineage trap (P4-S10b, Q4-S12-6 = A):</b> this exception extends
/// <see cref="System.InvalidOperationException"/>, which means any
/// <c>catch (InvalidOperationException)</c> in a controller or service WILL
/// catch and possibly mis-handle insufficient-stock errors. This is intentional
/// for backward-compatibility with the existing <c>InvoiceController</c> catch,
/// but new code should either (a) catch <c>InsufficientStockException</c> by
/// its exact type, or (b) let it bubble to
/// <c>UnhandledExceptionMiddleware</c> which maps it to HTTP 409 uniformly.
/// </para>
/// </summary>
public class InsufficientStockException : InvalidOperationException
{
    public string SkuId { get; }
    public int Requested { get; }
    public int Available { get; }

    public InsufficientStockException(string skuId, int requested, int available)
        : base($"Insufficient stock for SKU {skuId}: requested {requested}, available {available}.")
    {
        SkuId = skuId;
        Requested = requested;
        Available = available;
    }
}
