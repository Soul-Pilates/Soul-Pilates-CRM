using SoulPilates.Modules.Payments.Contracts;
using MongoDB.Driver;

namespace SoulPilates.Modules.Payments.Application;

/// <summary>
/// Mongo standalone has no multi-document transactions. A unique _id serializes each
/// checkout across API replicas. Never steal a lock on timeout while a previous worker
/// may still be writing. Orphaned rows after process death require reconciliation.
/// </summary>
internal sealed class PaymentLock : IAsyncDisposable
{
    public string Id { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    private IMongoCollection<PaymentLock> _locks = null!;

    public static async Task<PaymentLock> TakeAsync(IMongoDatabase db, string scope)
    {
        var gate = new PaymentLock { Id = scope, _locks = db.GetCollection<PaymentLock>("PaymentLocks") };
        for (int i = 0; i < 100; i++)
        {
            try { await gate._locks.InsertOneAsync(gate); return gate; }
            catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                await Task.Delay(75);
            }
        }
        throw new InvalidOperationException("PAYMENT.BUSY");
    }

    public static async Task EnsureMovableAsync(IMongoDatabase db, string attendanceId)
    {
        if (await db.GetCollection<PayOsAttempt>("PayOsAttempts")
            .Find(x => x.AttendanceId == attendanceId && (x.Status == "CREATING" || x.Status == "PENDING" ||
                x.Status == "REVIEW" || x.Status == "APPLYING" || (x.Status == "CASH_READY" && x.ExpiresAt > DateTime.UtcNow))).AnyAsync())
            throw new InvalidOperationException("Payment in progress. Please wait for reconciliation.");
    }

    public async ValueTask DisposeAsync() => await _locks.DeleteOneAsync(x => x.Id == Id);
}
