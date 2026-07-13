using MongoDB.Driver;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

/// <summary>
/// Mongo-backed implementation of <see cref="IFundPoolService"/>. Derives
/// pool balances from the existing <c>MonthlyWashouts</c> and <c>Expenses</c>
/// collections — no separate "balance" document to maintain or drift.
///
/// <para>
/// Credits: every <see cref="MonthlyWashout"/> adds its <c>MarketingAllocation</c>
/// and <c>SavingsAllocation</c> to the respective pool.
/// </para>
/// <para>
/// Debits: every <see cref="Expense"/> with <c>FundSource == "MARKETING"</c> or
/// <c>"SAVINGS"</c> reduces the respective pool balance.
/// </para>
/// </summary>
public class FundPoolService : IFundPoolService
{
    private readonly IMongoCollection<MonthlyWashout> _washouts;
    private readonly IMongoCollection<Expense> _expenses;

    public FundPoolService(MongoDbContext dbContext)
    {
        _washouts = dbContext.GetCollection<MonthlyWashout>("MonthlyWashouts");
        _expenses = dbContext.GetCollection<Expense>("Expenses");
    }

    public async Task<FundPoolSummary> GetPoolBalancesAsync(CancellationToken ct = default)
    {
        // ── Credits: sum allocations from all computed washouts ────────────
        var allWashouts = await _washouts
            .Find(FilterDefinition<MonthlyWashout>.Empty)
            .ToListAsync(ct);

        var totalMarketingAllocated = allWashouts.Sum(w => w.MarketingAllocation);
        var totalSavingsAllocated = allWashouts.Sum(w => w.SavingsAllocation);

        // ── Debits: sum expenses tagged to each pool ──────────────────────
        var poolExpenses = await _expenses
            .Find(Builders<Expense>.Filter.In(e => e.FundSource, new[] { "MARKETING", "SAVINGS" }))
            .ToListAsync(ct);

        var totalMarketingSpent = poolExpenses.Where(e => e.FundSource == "MARKETING").Sum(e => e.Amount);
        var totalSavingsSpent = poolExpenses.Where(e => e.FundSource == "SAVINGS").Sum(e => e.Amount);

        var mktBalance = totalMarketingAllocated - totalMarketingSpent;
        var savBalance = totalSavingsAllocated - totalSavingsSpent;

        return new FundPoolSummary
        {
            Marketing = new PoolBalance
            {
                TotalAllocated = totalMarketingAllocated,
                TotalSpent = totalMarketingSpent,
                Balance = mktBalance,
                IsOverdrawn = mktBalance < 0,
            },
            Savings = new PoolBalance
            {
                TotalAllocated = totalSavingsAllocated,
                TotalSpent = totalSavingsSpent,
                Balance = savBalance,
                IsOverdrawn = savBalance < 0,
            },
        };
    }

    public async Task<FundPoolLedger> GetPoolLedgerAsync(string poolType, CancellationToken ct = default)
    {
        var normalised = (poolType ?? "").Trim().ToUpperInvariant();
        if (normalised != "MARKETING" && normalised != "SAVINGS")
        {
            throw new InvalidOperationException(
                $"Pool type must be 'MARKETING' or 'SAVINGS'; got '{poolType}'.");
        }

        // ── Collect all entries ───────────────────────────────────────────
        var entries = new List<LedgerEntry>();

        // Credits from washouts
        var allWashouts = await _washouts
            .Find(FilterDefinition<MonthlyWashout>.Empty)
            .ToListAsync(ct);

        foreach (var w in allWashouts)
        {
            var allocation = normalised == "MARKETING" ? w.MarketingAllocation : w.SavingsAllocation;
            var pctApplied = normalised == "MARKETING" ? w.MarketingPercentageApplied : w.SavingsPercentageApplied;

            entries.Add(new LedgerEntry
            {
                Type = "ALLOCATION",
                Year = w.Year,
                Month = w.Month,
                Amount = allocation,
                Description = $"{w.Year}-{w.Month:D2} washout ({pctApplied}% of net){(w.Locked ? " 🔒" : "")}",
                Date = w.CalculatedAt,
            });
        }

        // Debits from expenses
        var poolExpenses = await _expenses
            .Find(Builders<Expense>.Filter.Eq(e => e.FundSource, normalised))
            .SortBy(e => e.DateIncurred)
            .ToListAsync(ct);

        foreach (var e in poolExpenses)
        {
            entries.Add(new LedgerEntry
            {
                Type = "EXPENSE",
                Year = e.DateIncurred.Year,
                Month = e.DateIncurred.Month,
                Amount = e.Amount,
                Description = e.Description,
                ExpenseId = e.Id,
                Category = e.Category,
                Date = e.DateIncurred,
            });
        }

        // ── Sort chronologically and compute running balance ──────────────
        // Allocations sort by (Year, Month, then Date). Expenses sort by Date.
        // Within the same month, allocations come first (credit before debit).
        entries.Sort((a, b) =>
        {
            var dateCompare = a.Date.CompareTo(b.Date);
            if (dateCompare != 0) return dateCompare;
            // Within same date, allocations first
            if (a.Type == "ALLOCATION" && b.Type != "ALLOCATION") return -1;
            if (a.Type != "ALLOCATION" && b.Type == "ALLOCATION") return 1;
            return 0;
        });

        decimal running = 0;
        foreach (var entry in entries)
        {
            if (entry.Type == "ALLOCATION")
                running += entry.Amount;
            else
                running -= entry.Amount;
            entry.RunningBalanceAfter = running;
        }

        return new FundPoolLedger
        {
            PoolType = normalised,
            Entries = entries,
            RunningBalance = running,
        };
    }
}
