namespace SoulPilates.Core.DTOs;

/// <summary>
/// SPM-110 — optional body for the customer/admin cancel-booking endpoint.
/// <para>
/// <see cref="SeatsToCancel"/> lets a customer release a SINGLE seat (or X seats)
/// from a multi-seat group booking (<see cref="SoulPilates.Core.Entities.Attendance.Quantity"/> &gt; 1)
/// instead of the whole row. The refund policy is identical to a full cancel,
/// applied PER seat: in-window cancels refund <c>SeatsToCancel</c> package credits
/// and reduce any linked invoice proportionally; late cancels forfeit those seats.
/// </para>
/// <para>
/// Backward-compatible: when the body is omitted or <see cref="SeatsToCancel"/> is
/// null / &le; 0 / &ge; the booking's Quantity, the endpoint performs the legacy
/// FULL cancel (the entire booking is cancelled), exactly as before.
/// </para>
/// </summary>
public class CancelBookingRequest
{
    /// <summary>
    /// How many seats to release from this booking. Null (or any value that meets
    /// or exceeds the booking's current Quantity) means "cancel the whole booking".
    /// </summary>
    public int? SeatsToCancel { get; set; }
}
