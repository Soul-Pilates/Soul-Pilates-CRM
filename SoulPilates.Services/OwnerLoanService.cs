using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

/// <summary>
/// Mongo-backed implementation of the inter-owner loan ledger.
/// <para>
/// Validation rules at create-time:
/// <list type="bullet">
///   <item>Lender and borrower must be distinct.</item>
///   <item>Both parties must have an <c>OwnerProfile</c> (i.e. they're owners, not generic staff).</item>
///   <item>Original principal must be strictly positive.</item>
/// </list>
/// </para>
/// <para>
/// <see cref="RecordPaymentAsync"/> uses <c>FindOneAndUpdate</c> to atomically
/// decrement <c>OutstandingPrincipal</c> — necessary so that two admins recording
/// repayments concurrently can't briefly double-spend the balance. The Mongo
/// filter additionally guards against overpayment (<c>OutstandingPrincipal &gt;= amount</c>).
/// </para>
/// </summary>
public class OwnerLoanService : IOwnerLoanService
{
    private readonly IMongoCollection<OwnerLoan> _loans;
    private readonly IMongoCollection<OwnerLoanPayment> _payments;
    private readonly IMongoCollection<OwnerProfile> _ownerProfiles;
    private readonly IAuditLogger _audit;

    public OwnerLoanService(MongoDbContext db, IAuditLogger audit)
    {
        _loans = db.GetCollection<OwnerLoan>("OwnerLoans");
        _payments = db.GetCollection<OwnerLoanPayment>("OwnerLoanPayments");
        _ownerProfiles = db.GetCollection<OwnerProfile>("OwnerProfiles");
        _audit = audit;

        // Compound index for the washout-side join: GetPaymentsForMonth.
        var paymentMonthIdx = Builders<OwnerLoanPayment>.IndexKeys
            .Ascending(p => p.Year)
            .Ascending(p => p.Month);
        _payments.Indexes.CreateOne(new CreateIndexModel<OwnerLoanPayment>(paymentMonthIdx,
            new CreateIndexOptions { Name = "ix_year_month" }));

        // Per-loan history lookups.
        var paymentLoanIdx = Builders<OwnerLoanPayment>.IndexKeys.Ascending(p => p.LoanId);
        _payments.Indexes.CreateOne(new CreateIndexModel<OwnerLoanPayment>(paymentLoanIdx,
            new CreateIndexOptions { Name = "ix_loan_id" }));
    }

    public async Task<IReadOnlyList<OwnerLoan>> ListAsync()
    {
        // Sort newest first so the loans page reads naturally.
        return await _loans.Find(_ => true)
            .SortByDescending(l => l.OpenedOn)
            .ToListAsync();
    }

    public async Task<OwnerLoan?> GetAsync(string loanId)
        => await _loans.Find(l => l.Id == loanId).FirstOrDefaultAsync();

    public async Task<OwnerLoan> CreateAsync(OwnerLoan loan)
    {
        if (string.IsNullOrWhiteSpace(loan.LenderStaffId) || string.IsNullOrWhiteSpace(loan.BorrowerStaffId))
        {
            throw new InvalidOperationException("Lender and borrower are both required.");
        }
        if (loan.LenderStaffId == loan.BorrowerStaffId)
        {
            throw new InvalidOperationException("Lender and borrower must be different owners.");
        }
        if (loan.OriginalPrincipal <= 0)
        {
            throw new InvalidOperationException("Original principal must be greater than 0.");
        }

        // Both parties must have an OwnerProfile — loans are an inter-owner
        // construct only. (Reimbursements for non-owner staff have a different
        // workflow in P2-S05.)
        var partyIds = new[] { loan.LenderStaffId, loan.BorrowerStaffId };
        var profiles = await _ownerProfiles.Find(p => partyIds.Contains(p.StaffId)).ToListAsync();
        if (profiles.Count != 2)
        {
            throw new InvalidOperationException(
                "Both lender and borrower must be owners (i.e. have an OwnerProfile).");
        }

        loan.OutstandingPrincipal = loan.OriginalPrincipal;
        loan.Status = "OPEN";
        loan.ClosedOn = null;
        loan.OpenedOn = loan.OpenedOn == default ? DateTime.UtcNow : loan.OpenedOn;
        loan.CreatedAt = DateTime.UtcNow;
        loan.UpdatedAt = DateTime.UtcNow;

        await _loans.InsertOneAsync(loan);

        // P4-S04 — audit trail. After commit so the event reflects reality.
        await _audit.LogAsync(
            action: "CREATE",
            entityType: "OwnerLoan",
            entityId: loan.Id!,
            after: new
            {
                loan.LenderStaffId,
                loan.BorrowerStaffId,
                loan.OriginalPrincipal,
                loan.OutstandingPrincipal,
                loan.OpenedOn,
                loan.Status,
            });

        return loan;
    }

    public async Task<OwnerLoan> RecordPaymentAsync(string loanId, decimal amount, int year, int month, string note)
    {
        if (amount <= 0)
        {
            throw new InvalidOperationException("Payment amount must be greater than 0.");
        }
        if (month < 1 || month > 12)
        {
            throw new InvalidOperationException("Month must be between 1 and 12.");
        }

        // Atomic decrement guarded by the OutstandingPrincipal >= amount check.
        // If two admins try to record a repayment that would together overdraw
        // the balance, only one wins; the other gets the "overpayment" error.
        var filter = Builders<OwnerLoan>.Filter.And(
            Builders<OwnerLoan>.Filter.Eq(l => l.Id, loanId),
            Builders<OwnerLoan>.Filter.Eq(l => l.Status, "OPEN"),
            Builders<OwnerLoan>.Filter.Gte(l => l.OutstandingPrincipal, amount));

        var update = Builders<OwnerLoan>.Update
            .Inc(l => l.OutstandingPrincipal, -amount)
            .Set(l => l.UpdatedAt, DateTime.UtcNow);

        var updated = await _loans.FindOneAndUpdateAsync(
            filter, update,
            new FindOneAndUpdateOptions<OwnerLoan> { ReturnDocument = ReturnDocument.After });

        if (updated is null)
        {
            // Either the loan doesn't exist, is closed, or the amount would overpay.
            // Re-read to give the caller a helpful error.
            var existing = await GetAsync(loanId);
            if (existing is null) throw new InvalidOperationException("Loan not found.");
            if (existing.Status == "CLOSED") throw new InvalidOperationException("Loan is already closed.");
            throw new InvalidOperationException(
                $"Payment of {amount} would overpay the loan (outstanding {existing.OutstandingPrincipal}).");
        }

        // If the decrement just zeroed it out, transition to CLOSED.
        if (updated.OutstandingPrincipal == 0 && updated.Status == "OPEN")
        {
            await _loans.UpdateOneAsync(
                l => l.Id == loanId,
                Builders<OwnerLoan>.Update
                    .Set(l => l.Status, "CLOSED")
                    .Set(l => l.ClosedOn, DateTime.UtcNow));
            updated.Status = "CLOSED";
            updated.ClosedOn = DateTime.UtcNow;
        }

        // Persist the ledger row. The decrement landed first so the ledger never
        // contains a row that wasn't applied.
        await _payments.InsertOneAsync(new OwnerLoanPayment
        {
            LoanId = loanId,
            Year = year,
            Month = month,
            Amount = amount,
            Source = "MANUAL",
            AppliedAt = DateTime.UtcNow,
            Note = note ?? string.Empty,
        });

        // P4-S04 — audit trail. STATUS_CHANGE when the payment closes the loan,
        // PAYMENT_RECORDED otherwise so the timeline reads naturally.
        var auditAction = updated.Status == "CLOSED" ? "LOAN_CLOSED" : "PAYMENT_RECORDED";
        await _audit.LogAsync(
            action: auditAction,
            entityType: "OwnerLoan",
            entityId: loanId,
            metadata: new { amount, year, month, note = note ?? string.Empty },
            after: new { updated.OutstandingPrincipal, updated.Status });

        return updated;
    }

    public async Task<IReadOnlyList<OwnerLoanPayment>> ListPaymentsForMonthAsync(int year, int month)
        => await _payments.Find(p => p.Year == year && p.Month == month).ToListAsync();

    public async Task<IReadOnlyList<OwnerLoanPayment>> ListPaymentsForLoanAsync(string loanId)
        => await _payments.Find(p => p.LoanId == loanId)
            .SortByDescending(p => p.AppliedAt)
            .ToListAsync();
}
