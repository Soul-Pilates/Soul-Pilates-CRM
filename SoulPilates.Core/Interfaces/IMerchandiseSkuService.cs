using SoulPilates.Core.Entities;

namespace SoulPilates.Core.Interfaces;

public interface IMerchandiseSkuService
{
    Task<List<MerchandiseSku>> GetAllAsync();
    Task<List<MerchandiseSku>> GetByProductIdAsync(string productId);
    Task<MerchandiseSku?> GetByIdAsync(string id);

    Task<MerchandiseSku> CreateAsync(MerchandiseSku sku);
    Task UpdateAsync(string id, MerchandiseSku sku);

    /// <summary>
    /// Soft-delete with a referential-integrity guard: throws if the SKU is
    /// pointed at by any historical <see cref="InvoiceLine.VariantId"/>.
    /// </summary>
    Task DeleteAsync(string id);

    /// <summary>
    /// Atomic stock decrement. Uses a filter-guarded <c>$inc</c> that matches only
    /// when <c>StockQuantity &gt;= quantity</c>, so two concurrent POS sales of
    /// the last unit can't both succeed. Returns <c>false</c> when the deduction
    /// would push the SKU below zero (no mutation occurs in that case).
    /// </summary>
    Task<bool> TryDeductAsync(string skuId, int quantity);

    /// <summary>
    /// Unconditional stock increment. Used by <c>StockReceiptService</c> when a
    /// shipment is logged. Returns the post-increment quantity for caller audit.
    /// </summary>
    Task<int> IncrementAsync(string skuId, int quantity);
}
