using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

public class StockReceiptService : IStockReceiptService
{
    private readonly IMongoCollection<StockReceipt> _receipts;
    private readonly IMerchandiseSkuService _skuService;

    public StockReceiptService(MongoDbContext context, IMerchandiseSkuService skuService)
    {
        _receipts   = context.GetCollection<StockReceipt>("StockReceipts");
        _skuService = skuService;
    }

    public async Task<List<StockReceipt>> GetAllAsync() =>
        await _receipts.Find(Builders<StockReceipt>.Filter.Empty)
            .SortByDescending(r => r.ReceiptDate)
            .ToListAsync();

    public async Task<StockReceipt?> GetByIdAsync(string id) =>
        await _receipts.Find(r => r.Id == id).FirstOrDefaultAsync();

    public async Task<StockReceipt> CreateAsync(StockReceipt receipt)
    {
        if (receipt is null) throw new ArgumentNullException(nameof(receipt));
        if (receipt.Lines is null || receipt.Lines.Count == 0)
            throw new ArgumentException("Stock receipt must have at least one line.", nameof(receipt));

        foreach (var line in receipt.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.MerchandiseSkuId))
                throw new ArgumentException("Each line must point at a MerchandiseSku.", nameof(receipt));
            if (line.QuantityIn <= 0)
                throw new ArgumentException("Each line QuantityIn must be > 0.", nameof(receipt));
        }

        if (receipt.ReceiptDate == default)
            receipt.ReceiptDate = DateTime.UtcNow;
        receipt.CreatedAt = DateTime.UtcNow;
        receipt.UpdatedAt = DateTime.UtcNow;

        await _receipts.InsertOneAsync(receipt);

        // Fan-out to SKU increments. Each is its own atomic write; we don't
        // wrap in a Mongo transaction because we're not on a replica set yet
        // (same posture as VoucherService.RedeemAsync / PromotionService.RedeemAsync).
        foreach (var line in receipt.Lines)
        {
            await _skuService.IncrementAsync(line.MerchandiseSkuId, line.QuantityIn);
        }

        return receipt;
    }
}
