namespace SoulPilates.Core.Exceptions;

/// <summary>
/// Thrown by accounting/payroll mutators when they are asked to write into a
/// month whose <see cref="SoulPilates.Core.Entities.MonthlyWashout"/> has been
/// locked (P2-S07 + P5 financial-integrity).
///
/// <para>
/// Locked months are immutable by design — owners have already paid out cash
/// against the washout numbers, and any retroactive change would silently
/// re-shape the previously-signed-off totals. To make a legitimate correction
/// the admin must first call the formal "Unlock" workflow on the washout,
/// which is audited.
/// </para>
///
/// <para>
/// The API layer maps this to HTTP <c>409 Conflict</c> rather than 400 so the
/// frontend can show a "this month is locked — unlock it first" toast.
/// </para>
/// </summary>
public class LockedWashoutException : InvalidOperationException
{
    public int Year { get; }
    public int Month { get; }

    public LockedWashoutException(int year, int month)
        : base($"Washout for {year}-{month:D2} is locked. Unlock it before recording changes for this period.")
    {
        Year = year;
        Month = month;
    }
}
