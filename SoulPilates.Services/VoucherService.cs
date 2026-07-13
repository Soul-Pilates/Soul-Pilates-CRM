using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

public class VoucherService : IVoucherService
{
    private readonly IMongoCollection<VoucherBatch> _batches;
    private readonly IMongoCollection<VoucherRedemption> _redemptions;
    private readonly IMongoCollection<Invoice> _invoices;

    public VoucherService(MongoDbContext context)
    {
        _batches     = context.GetCollection<VoucherBatch>("VoucherBatches");
        _redemptions = context.GetCollection<VoucherRedemption>("VoucherRedemptions");
        _invoices    = context.GetCollection<Invoice>("Invoices");
    }

    public async Task<VoucherBatch> CreateBatchAsync(VoucherBatch batch)
    {
        batch.CreatedAt = DateTime.UtcNow;
        batch.UpdatedAt = DateTime.UtcNow;
        // Defensive: never trust the client's redemption count on create.
        batch.RedeemedCount = 0;
        await _batches.InsertOneAsync(batch);
        return batch;
    }

    public async Task<IEnumerable<VoucherBatch>> ListBatchesAsync(string? partnerId = null)
    {
        var filter = string.IsNullOrEmpty(partnerId)
            ? Builders<VoucherBatch>.Filter.Empty
            : Builders<VoucherBatch>.Filter.Eq(b => b.PartnerId, partnerId);

        return await _batches
            .Find(filter)
            .SortByDescending(b => b.DroppedAt)
            .ToListAsync();
    }

    public async Task<VoucherBatch?> GetBatchAsync(string id) =>
        await _batches.Find(b => b.Id == id).FirstOrDefaultAsync();

    public async Task<bool> UpdateBatchAsync(string id, VoucherBatch update)
    {
        // Whitelist of admin-mutable fields. RedeemedCount is excluded so a
        // stale client-side copy can't roll back a redemption made by the POS.
        var u = Builders<VoucherBatch>.Update
            .Set(b => b.PartnerId, update.PartnerId)
            .Set(b => b.Quantity, update.Quantity)
            .Set(b => b.VoucherType, update.VoucherType)
            .Set(b => b.Value, update.Value)
            .Set(b => b.DroppedByStaffName, update.DroppedByStaffName)
            .Set(b => b.DroppedAt, update.DroppedAt)
            .Set(b => b.ExpiresAt, update.ExpiresAt)
            .Set(b => b.Notes, update.Notes)
            .Set(b => b.UpdatedAt, DateTime.UtcNow);

        var res = await _batches.UpdateOneAsync(b => b.Id == id, u);
        return res.ModifiedCount > 0;
    }

    public async Task<bool> DeleteBatchAsync(string id)
    {
        var res = await _batches.DeleteOneAsync(b => b.Id == id);
        return res.DeletedCount > 0;
    }

    public async Task<IEnumerable<VoucherBatch>> ListActiveBatchesAsync()
    {
        var now = DateTime.UtcNow;
        // Server-side: not exhausted AND (no expiry OR expiry in the future).
        // We use a manual expression (no $expr) so the filter remains index-friendly
        // if/when we add a compound (PartnerId, ExpiresAt, RedeemedCount) index.
        var filter = Builders<VoucherBatch>.Filter.Or(
            Builders<VoucherBatch>.Filter.Eq(b => b.ExpiresAt, (DateTime?)null),
            Builders<VoucherBatch>.Filter.Gt(b => b.ExpiresAt, now)
        );

        // The "remaining > 0" check needs $expr because it compares two fields.
        var allCandidates = await _batches.Find(filter).ToListAsync();
        return allCandidates.Where(b => b.RedeemedCount < b.Quantity);
    }

    public async Task<VoucherRedemption> RedeemAsync(
        string batchId,
        string invoiceId,
        string clientId,
        decimal discountApplied)
    {
        if (string.IsNullOrEmpty(batchId)) throw new ArgumentException("batchId required.", nameof(batchId));
        if (string.IsNullOrEmpty(invoiceId)) throw new ArgumentException("invoiceId required.", nameof(invoiceId));
        if (discountApplied < 0) throw new ArgumentException("discountApplied must be non-negative.", nameof(discountApplied));

        // 1) Fetch + validate.
        var batch = await _batches.Find(b => b.Id == batchId).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException($"Voucher batch {batchId} not found.");

        if (batch.ExpiresAt is { } expiry && expiry <= DateTime.UtcNow)
            throw new InvalidOperationException("This voucher batch has expired.");

        if (batch.RedeemedCount >= batch.Quantity)
            throw new InvalidOperationException("This voucher batch has no remaining vouchers.");

        // 2) Atomically increment, but only if there's still room. The
        //    filter+$inc combination guards against two simultaneous redemptions
        //    pushing RedeemedCount past Quantity.
        var incFilter = Builders<VoucherBatch>.Filter.And(
            Builders<VoucherBatch>.Filter.Eq(b => b.Id, batchId),
            Builders<VoucherBatch>.Filter.Where(b => b.RedeemedCount < b.Quantity)
        );
        var incUpdate = Builders<VoucherBatch>.Update
            .Inc(b => b.RedeemedCount, 1)
            .Set(b => b.UpdatedAt, DateTime.UtcNow);

        var incResult = await _batches.UpdateOneAsync(incFilter, incUpdate);
        if (incResult.ModifiedCount == 0)
        {
            // Lost the race - someone else just took the last voucher.
            throw new InvalidOperationException("Voucher batch was just exhausted by a concurrent sale.");
        }

        // 3) Write the redemption record.
        var redemption = new VoucherRedemption
        {
            BatchId         = batchId,
            InvoiceId       = invoiceId,
            ClientId        = clientId,
            RedeemedAt      = DateTime.UtcNow,
            DiscountApplied = discountApplied,
        };
        await _redemptions.InsertOneAsync(redemption);

        // 4) Back-link from the invoice (best-effort; failure here is logged
        //    but doesn't roll back the redemption - the redemption record itself
        //    already carries the InvoiceId).
        await _invoices.UpdateOneAsync(
            i => i.Id == invoiceId,
            Builders<Invoice>.Update.Set(i => i.VoucherRedemptionId, redemption.Id));

        return redemption;
    }
}
