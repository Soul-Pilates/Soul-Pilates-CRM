using SoulPilates.Core.Entities;

namespace SoulPilates.Core.Interfaces;

public interface IStockReceiptService
{
    Task<List<StockReceipt>> GetAllAsync();
    Task<StockReceipt?> GetByIdAsync(string id);

    /// <summary>
    /// Persists the receipt header and fans each line out to
    /// <see cref="IMerchandiseSkuService.IncrementAsync"/> so the on-hand stock
    /// jumps by the received quantity. Rejects empty <c>Lines</c> and any line
    /// with <c>QuantityIn &lt;= 0</c>.
    /// </summary>
    Task<StockReceipt> CreateAsync(StockReceipt receipt);
}
