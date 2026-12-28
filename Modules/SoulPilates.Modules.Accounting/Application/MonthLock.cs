using MongoDB.Driver;
using SoulPilates.Modules.Accounting.Contracts;

namespace SoulPilates.Modules.Accounting.Application;

internal sealed class MonthLock(IMongoDatabase db) : IMonthLock
{
    private readonly IMongoCollection<MonthlyWashout> _washouts = db.GetCollection<MonthlyWashout>("MonthlyWashouts");

    /// <summary>
    /// Reusable guard — throws <see cref="LockedWashoutException"/> if the
    /// month implied by <paramref name="year"/>/<paramref name="month"/> has a
    /// <c>MonthlyWashout</c> row with <c>Locked=true</c>. Called from every
    /// accounting mutator that touches a financial period.
    ///
    /// <para>
    /// Designed to be the canonical "is this period closed?" check across the
    /// codebase — if you find yourself querying <c>_washouts</c> for the same
    /// purpose, call this instead. Centralising it means a future change to
    /// the locking semantics (e.g. quarter-level locking) only edits one place.
    /// </para>
    /// </summary>
    public async Task AssertOpenAsync(int year, int month)
    {
        var washout = await _washouts
            .Find(w => w.Year == year && w.Month == month)
            .FirstOrDefaultAsync();
        if (washout is { Locked: true })
        {
            throw new LockedWashoutException(year, month);
        }
    }
}
