namespace SoulPilates.Modules.Payments.Contracts;

public class CreateIntentRequest
{
    public string AttendanceId { get; set; } = null!;
    public string PaymentMethod { get; set; } = null!;
    public string? GuestToken { get; set; }
}

public sealed record BalanceRequest(string AttendanceId, string Method, decimal? Expected, long? CashOrderCode = null);
public sealed record CancelBookingQrRequest(string AttendanceId, long OrderCode, string? GuestToken);
