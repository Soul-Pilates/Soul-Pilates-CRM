using SoulPilates.Core.Entities;

namespace SoulPilates.Core.Interfaces;

/// <summary>
/// Voucher-batch CRUD (SOW A.11.2). Per slice P1-S11 this only covers admin
/// management; redemption flow ships in P1-S12.
/// </summary>
public interface IVoucherService
{
    Task<VoucherBatch> CreateBatchAsync(VoucherBatch batch);

    Task<IEnumerable<VoucherBatch>> ListBatchesAsync(string? partnerId = null);

    Task<VoucherBatch?> GetBatchAsync(string id);

    Task<bool> UpdateBatchAsync(string id, VoucherBatch update);

    Task<bool> DeleteBatchAsync(string id);

    /// <summary>
    /// Active = <c>RedeemedCount &lt; Quantity</c> AND
    /// (<c>ExpiresAt</c> is null OR <c>ExpiresAt</c> in the future).
    /// Used to populate the POS dropdown.
    /// </summary>
    Task<IEnumerable<VoucherBatch>> ListActiveBatchesAsync();

    /// <summary>
    /// Atomically redeem one voucher from <paramref name="batchId"/> against
    /// <paramref name="invoiceId"/>. Validates the batch is active + has remaining,
    /// writes a <see cref="VoucherRedemption"/>, and increments
    /// <c>VoucherBatch.RedeemedCount</c> via <c>$inc</c>.
    /// Throws if the batch is exhausted or expired.
    /// </summary>
    /// <returns>The newly-created redemption record.</returns>
    Task<VoucherRedemption> RedeemAsync(
        string batchId,
        string invoiceId,
        string clientId,
        decimal discountApplied);
}
