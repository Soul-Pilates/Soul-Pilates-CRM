using SoulPilates.Core.Entities;

namespace SoulPilates.Core.Interfaces;

public interface ICustomerBookingService
{
    Task<IEnumerable<Attendance>> GetMyBookingsAsync(string clientId);
    Task<IEnumerable<object>> GetMyBookingsEnrichedAsync(string clientId);
    /// <summary>
    /// Cancel a booking via customer self-service. SPM-110: pass
    /// <paramref name="seatsToCancel"/> to release only some seats of a
    /// multi-seat group booking; null (or a value ≥ the booking's Quantity)
    /// performs the legacy FULL cancel.
    /// </summary>
    Task<object> CancelBookingAsync(string clientId, string attendanceId, int? seatsToCancel = null);
    Task<IEnumerable<ClientPackage>> GetMyPackagesAsync(string clientId);

    // ── Late Reschedule ──────────────────────────────────────────────────────────

    /// <summary>
    /// Reschedule a booking to a different session during the late-cancel window
    /// instead of forfeiting the credit/payment. Returns a result object with
    /// success/failure details and the new attendance ID.
    /// </summary>
    Task<object> RescheduleBookingAsync(string clientId, string attendanceId, string newSessionId);

    /// <summary>
    /// Checks whether the customer is currently eligible for a late reschedule
    /// (based on their account-level or booking-level usage against the configured limit).
    /// Returns the eligibility flag plus remaining count.
    /// </summary>
    Task<(bool eligible, int remaining, int max)> GetRescheduleEligibilityAsync(string clientId);

    /// <summary>
    /// Admin action: reset the customer's late-reschedule grace so they can
    /// reschedule again this month. Callable from the admin client-profile page.
    /// </summary>
    Task<bool> ResetRescheduleGraceAsync(string clientId);
}
