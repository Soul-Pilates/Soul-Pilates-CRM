using MongoDB.Driver;
using SoulPilates.Modules.Payroll.Contracts;

namespace SoulPilates.Modules.Payroll.Application;

internal sealed class BonusService : IBonusService
{
    private readonly IMongoCollection<Bonus> _bonuses;
    private readonly IAuditLogger _audit;
    private readonly IMonthLock _monthLock;

    public BonusService(IMongoDatabase db, IAuditLogger audit, IMonthLock monthLock)
    {
        _bonuses = db.GetCollection<Bonus>("Bonuses");
        _audit = audit;
        _monthLock = monthLock;
        // Bonuses: (Year, Month) compound — every list query is month-scoped.
        var bKeys = Builders<Bonus>.IndexKeys
            .Ascending(b => b.Year)
            .Ascending(b => b.Month);
        _bonuses.Indexes.CreateOne(new CreateIndexModel<Bonus>(bKeys,
            new CreateIndexOptions { Name = "ix_year_month" }));
    }

    public async Task<Bonus> RecordBonusAsync(Bonus bonus)
    {
        if (bonus.Amount <= 0)
            throw new InvalidOperationException("Bonus amount must be greater than 0.");
        if (bonus.Month < 1 || bonus.Month > 12)
            throw new InvalidOperationException("Month must be between 1 and 12.");
        if (string.IsNullOrWhiteSpace(bonus.RecipientStaffName))
            throw new InvalidOperationException("Recipient name is required.");

        bonus.RecipientStaffName = bonus.RecipientStaffName.Trim();
        bonus.PaidStatus = "PENDING";
        bonus.AuthorisedAt = DateTime.UtcNow;

        // Bonuses are tied to a specific (Year, Month) on the bonus row —
        // refuse to write one into a locked month.
        await _monthLock.AssertOpenAsync(bonus.Year, bonus.Month);

        await _bonuses.InsertOneAsync(bonus);

        // P4-S04 — audit bonus creation.
        await _audit.LogAsync(
            action: "BONUS_AWARDED",
            entityType: "Bonus",
            entityId: bonus.Id!,
            entityLabel: bonus.RecipientStaffName,
            after: new { bonus.RecipientStaffName, bonus.Amount, bonus.Year, bonus.Month, bonus.Reason });

        return bonus;
    }

    public async Task<IReadOnlyList<Bonus>> ListBonusesByMonthAsync(int month, int year)
    {
        return await _bonuses
            .Find(b => b.Year == year && b.Month == month)
            .SortByDescending(b => b.AuthorisedAt)
            .ToListAsync();
    }

    public async Task<Bonus> MarkBonusPaidAsync(string bonusId)
    {
        var update = Builders<Bonus>.Update
            .Set(b => b.PaidStatus, "PAID")
            .Set(b => b.PaidAt, DateTime.UtcNow);
        var result = await _bonuses.FindOneAndUpdateAsync(
            b => b.Id == bonusId,
            update,
            new FindOneAndUpdateOptions<Bonus> { ReturnDocument = ReturnDocument.After });
        if (result is null)
            throw new InvalidOperationException("Bonus not found.");

        // P4-S04 — audit paid transition.
        await _audit.LogAsync(
            action: "BONUS_PAID",
            entityType: "Bonus",
            entityId: bonusId,
            entityLabel: result.RecipientStaffName,
            before: new { PaidStatus = "PENDING" },
            after: new { PaidStatus = "PAID", result.PaidAt });

        return result;
    }

    public async Task DeleteBonusAsync(string bonusId)
    {
        var bonus = await _bonuses.Find(b => b.Id == bonusId).FirstOrDefaultAsync();
        var result = await _bonuses.DeleteOneAsync(b => b.Id == bonusId);
        if (result.DeletedCount == 0)
            throw new InvalidOperationException("Bonus not found.");

        // P4-S04 — audit deletion. `bonus` will be non-null here because the
        // DeleteOne above succeeded; the null-check is defensive.
        if (bonus is not null)
        {
            await _audit.LogAsync(
                action: "DELETE",
                entityType: "Bonus",
                entityId: bonusId,
                entityLabel: bonus.RecipientStaffName,
                before: new { bonus.RecipientStaffName, bonus.Amount, bonus.Year, bonus.Month, bonus.Reason });
        }
    }
}
