using System.Collections.Generic;
using System.Threading.Tasks;
using SoulPilates.Core.Entities;

namespace SoulPilates.Core.Interfaces;

/// <summary>
/// P4-S02 — Class waitlist + auto-promotion.
///
/// <para>
/// Public surface used by <see cref="SoulPilates.API.Controllers.BookingController"/>
/// (customer-facing join / leave / position-check) and by
/// <see cref="ICustomerBookingService.CancelBookingAsync"/> (auto-promotion hook
/// fired when a cancellation opens a slot).
/// </para>
/// </summary>
public interface IWaitlistService
{
    /// <summary>
    /// Add the client to the FIFO waitlist for the given session.
    ///
    /// <para>
    /// Throws <see cref="SoulPilates.Core.Exceptions.BusinessRuleException"/>
    /// when the session is not actually full, when the client already has an
    /// active <see cref="Attendance"/> for the session, or when the client is
    /// already on this session's waitlist (idempotency).
    /// </para>
    /// </summary>
    Task<WaitlistEntry> JoinAsync(
        string sessionId,
        string clientId,
        string clientName,
        string? clientPhone,
        string? clientEmail,
        string? packageInstanceId,
        string? goals,
        string? equipmentType);

    /// <summary>
    /// Returns the 1-indexed FIFO position of the client on the session's
    /// waitlist, or <c>0</c> if the client is not on it.
    /// </summary>
    Task<int> GetPositionAsync(string sessionId, string clientId);

    /// <summary>
    /// All ACTIVE entries for the session, ordered by <c>JoinedAt</c>.
    /// Admin-facing visibility surface (calendar.astro session-detail panel).
    /// </summary>
    Task<IEnumerable<WaitlistEntry>> GetActiveForSessionAsync(string sessionId);

    /// <summary>
    /// All non-finalised entries for the client (status == ACTIVE),
    /// ordered by session <c>StartTime</c>. Backs the customer
    /// my-bookings &quot;Your waitlist&quot; section.
    /// </summary>
    Task<IEnumerable<WaitlistEntry>> GetMyActiveAsync(string clientId);

    /// <summary>
    /// Mark the entry as CANCELLED. Only the owning client may leave —
    /// callers must guard the JWT <c>clientId</c> against the entry's
    /// <see cref="WaitlistEntry.ClientId"/>.
    /// </summary>
    Task<bool> LeaveAsync(string clientId, string entryId);

    /// <summary>
    /// Promote the oldest ACTIVE entry for the session into a
    /// <c>RESERVED</c> <see cref="Attendance"/>, increment
    /// <see cref="CalendarSession.CurrentBookings"/>, cascade-cancel
    /// the client's other ACTIVE waitlist entries (Q4-S02-3 default A),
    /// and fire an opt-in promotion email.
    ///
    /// <para>
    /// Returns <c>null</c> if there is no eligible entry — either the queue
    /// is empty, the session has already started, or the session is no
    /// longer SCHEDULED. Invoked by
    /// <see cref="ICustomerBookingService.CancelBookingAsync"/>.
    /// </para>
    /// </summary>
    Task<Attendance?> TryPromoteNextAsync(string sessionId);

    /// <summary>
    /// Bulk-cancel all ACTIVE entries for a session — invoked when admin
    /// cancels the whole session (where no promotion makes sense).
    /// </summary>
    Task<int> CancelAllForSessionAsync(string sessionId);
}
