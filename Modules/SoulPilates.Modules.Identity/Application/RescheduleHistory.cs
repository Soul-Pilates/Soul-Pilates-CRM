using MongoDB.Driver;
using SoulPilates.Modules.Identity.Contracts;

namespace SoulPilates.Modules.Identity.Application;

internal sealed class RescheduleHistory(IMongoDatabase db) : IRescheduleHistory
{
    private readonly IMongoCollection<CustomerAccount> _accounts = db.GetCollection<CustomerAccount>("CustomerAccounts");

    public async Task<IReadOnlyList<DateTime>?> GetUsageAsync(string clientId) =>
        (await _accounts.Find(a => a.ClientId == clientId).FirstOrDefaultAsync())?.LateRescheduleUsedDates;

    public async Task RecordAsync(string clientId, string attendanceId)
    {
        var account = await _accounts.Find(a => a.ClientId == clientId).FirstOrDefaultAsync();
        if (account != null)
        {
            var accountUpdate = Builders<CustomerAccount>.Update
                .Push(a => a.LateRescheduleUsedDates, DateTime.UtcNow)
                .Push(a => a.RescheduledAttendanceIds, attendanceId)
                .Set(a => a.UpdatedAt, DateTime.UtcNow);
            await _accounts.UpdateOneAsync(a => a.Id == account.Id, accountUpdate);
        }
    }

    public async Task<bool> ResetAsync(string clientId)
    {
        var account = await _accounts.Find(a => a.ClientId == clientId).FirstOrDefaultAsync();
        if (account == null) return false;

        var update = Builders<CustomerAccount>.Update
            .Set(a => a.LateRescheduleUsedDates, new List<DateTime>())
            .Set(a => a.RescheduledAttendanceIds, new List<string>())
            .Set(a => a.UpdatedAt, DateTime.UtcNow);
        var result = await _accounts.UpdateOneAsync(a => a.Id == account.Id, update);
        return result.ModifiedCount > 0;
    }
}
