using MongoDB.Driver;
using SoulPilates.Modules.Accounting.Contracts;

namespace SoulPilates.Modules.Accounting.Application;

internal sealed class SalaryExpenses(IMongoDatabase db) : ISalaryExpenses
{
    public async Task<decimal> TotalAsync(string staffId, DateTime start, DateTime end) =>
        (await db.GetCollection<Expense>("Expenses")
            .Find(e => e.SalaryForStaffId == staffId && e.DateIncurred >= start && e.DateIncurred <= end)
            .ToListAsync()).Sum(e => e.Amount);
}
