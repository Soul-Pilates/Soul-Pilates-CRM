namespace SoulPilates.Modules.Scheduling.Contracts;

public enum BookingEvent { NewBooking, NoShow, BookingCancelled, BookingRescheduled, ClassReassigned, PaymentReceived }

public sealed class BookingPush
{
    public string Title { get; set; } = "Soul Pilates";
    public string Body { get; set; } = "";
    public string? Icon { get; set; }
    public string? Badge { get; set; }
    public string? Url { get; set; }
    public string? Tag { get; set; }
}

public interface IBookingNotifications
{
    Task PublishAsync(string userId, BookingEvent category, BookingPush payload);
    Task PublishToRolesAsync(IEnumerable<string> roles, BookingEvent category, BookingPush payload);
}
