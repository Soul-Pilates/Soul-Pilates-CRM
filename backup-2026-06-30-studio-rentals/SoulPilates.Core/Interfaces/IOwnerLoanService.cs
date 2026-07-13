using SoulPilates.Core.Entities;

namespace SoulPilates.Core.Interfaces;

/// <summary>
/// Sanctioned writer for <see cref="OwnerLoan"/> + <see cref="OwnerLoanPayment"/>.
/// Validates lender ≠ borrower, enforces both parties have an <c>OwnerProfile</c>,
/// and atomically decrements the loan's outstanding principal on payment.
/// </summary>
public interface IOwnerLoanService
{
    Task<IReadOnlyList<OwnerLoan>> ListAsync();
    Task<OwnerLoan?> GetAsync(string loanId);
    Task<OwnerLoan> CreateAsync(OwnerLoan loan);

    /// <summary>
    /// Records a repayment against the loan. Decrements <c>OutstandingPrincipal</c>;
    /// when it hits 0, sets <c>Status="CLOSED"</c> and <c>ClosedOn=now</c>. Rejects
    /// overpayment (an amount that would push the balance below 0).
    /// </summary>
    Task<OwnerLoan> RecordPaymentAsync(string loanId, decimal amount, int year, int month, string note);

    /// <summary>Returns all payments tagged for the given (Year, Month) — fed to the washout engine.</summary>
    Task<IReadOnlyList<OwnerLoanPayment>> ListPaymentsForMonthAsync(int year, int month);

    /// <summary>Lists all payment history for a single loan (admin display).</summary>
    Task<IReadOnlyList<OwnerLoanPayment>> ListPaymentsForLoanAsync(string loanId);
}
