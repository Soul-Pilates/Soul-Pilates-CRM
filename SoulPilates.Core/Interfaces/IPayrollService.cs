using SoulPilates.Core.Entities;

namespace SoulPilates.Core.Interfaces;

/// <summary>
/// Calculates payroll for instructors based on completed sessions and the
/// commission ladder stored on each <see cref="Staff"/> row.
///
/// <para>
/// The legacy <c>InstructorContract</c> collection was retired in P2-S09. The
/// payroll service now reads <c>CommissionModel</c>, <c>Tiers</c>,
/// <c>GroupFlatRatePerClass</c>, <c>GroupRatePerHead</c>,
/// <c>HasTieredPrivateCommission</c>, <c>FlatPrivateCommissionPct</c>, and
/// <c>BaseSalary</c> directly from the staff record. This collapses the
/// dual-source confusion that made bonus / reimbursement work harder than
/// it needed to be.
/// </para>
/// </summary>
public interface IPayrollService
{
    /// <summary>
    /// Computes per-instructor payroll for the given period. Persists a
    /// <see cref="PayrollRun"/> row for audit and re-derives results idempotently.
    /// </summary>
    Task<PayrollRun> CalculatePayrollAsync(DateTime start, DateTime end);

    /// <summary>
    /// P3-S10 — live per-instructor recalc for the self-service portal.
    /// Same aggregation rules as <see cref="CalculatePayrollAsync"/> but
    /// scoped to a single instructor and **does NOT persist a
    /// <see cref="PayrollRun"/> row**. Every instructor dashboard refresh
    /// would otherwise mint a new audit row, which would muddy the
    /// monthly admin payroll history the studio owner actually cares
    /// about.
    /// </summary>
    /// <returns>
    /// Null if no <see cref="Staff"/> row exists for <paramref name="staffId"/>,
    /// or if the instructor has no completed sessions in the window —
    /// either way the controller surfaces an empty earnings view rather
    /// than a 500.
    /// </returns>
    Task<InstructorPayrollResult?> CalculateForInstructorAsync(string staffId, DateTime start, DateTime end);

    /// <summary>
    /// Sum of all instructors' earned commissions (group + private class
    /// earnings, excluding base salary) for the window. Non-persisting — used
    /// by the dashboard Business Summary to fold commissions into profit.
    /// Reuses the same aggregation as <see cref="CalculatePayrollAsync"/>.
    /// </summary>
    Task<decimal> CalculateTotalCommissionsAsync(DateTime start, DateTime end);
}
