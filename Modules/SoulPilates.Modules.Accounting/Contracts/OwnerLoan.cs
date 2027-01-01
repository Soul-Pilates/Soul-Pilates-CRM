using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Accounting.Contracts;

/// <summary>
/// Inter-owner loan record. Tracks the principal that one owner has loaned to the
/// company on behalf of another owner. Repayments are recorded month-by-month via
/// <see cref="OwnerLoanPayment"/> rows, which the washout pipeline (P2-S03) then
/// reads to mirror as a credit to the lender's distribution and a debit to the
/// borrower's.
///
/// <para>
/// Per P2-S04, the platform ships with the empty initial state — owners enter
/// their historical principal once they've reconciled it. The washout pipeline
/// no-ops when no loans exist.
/// </para>
/// </summary>
public class OwnerLoan : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string LenderStaffId { get; set; } = null!;

    [BsonRepresentation(BsonType.ObjectId)]
    public string BorrowerStaffId { get; set; } = null!;

    /// <summary>The principal at loan opening. Never mutated after creation.</summary>
    public decimal OriginalPrincipal { get; set; }

    /// <summary>
    /// Live remaining balance. Service-managed: decremented atomically by
    /// <c>OwnerLoanService.RecordPaymentAsync</c>. Clients MUST NOT write this
    /// field directly (the controller exposes no endpoint to do so).
    /// </summary>
    public decimal OutstandingPrincipal { get; set; }

    public DateTime OpenedOn { get; set; } = DateTime.UtcNow;

    public string Status { get; set; } = "OPEN"; // "OPEN" | "CLOSED"

    /// <summary>Set when the loan transitions to <c>CLOSED</c> (Outstanding hits 0).</summary>
    public DateTime? ClosedOn { get; set; }

    /// <summary>Free-form admin note (e.g. "Initial fitout overage covered by Santino").</summary>
    public string Note { get; set; } = string.Empty;
}
