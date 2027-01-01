using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Accounting.Contracts;

/// <summary>
/// One repayment event against an <see cref="OwnerLoan"/>. Recorded by the admin
/// via <c>POST /api/owner-loans/{id}/payments</c>. The (Year, Month) pair tags
/// the payment to a washout cycle — the accounting pipeline reads matching rows
/// when emitting <see cref="OwnerDistribution"/> entries so the loan repayment
/// flows from borrower to lender automatically.
/// </summary>
public class OwnerLoanPayment : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string LoanId { get; set; } = null!;

    public int Year { get; set; }
    public int Month { get; set; }

    public decimal Amount { get; set; }

    /// <summary>
    /// <c>"MANUAL"</c> when the admin recorded it via the loans page (P2-S04 only emits this).
    /// <c>"DISTRIBUTION_AUTO"</c> reserved for a future scheduled-repayment mode (Q-A).
    /// </summary>
    public string Source { get; set; } = "MANUAL";

    public DateTime AppliedAt { get; set; } = DateTime.UtcNow;

    public string Note { get; set; } = string.Empty;
}
