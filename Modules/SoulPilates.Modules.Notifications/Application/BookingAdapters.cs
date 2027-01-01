using SoulPilates.Modules.Notifications.Contracts;

namespace SoulPilates.Modules.Notifications.Application;

internal sealed class BookingNotifications(INotificationPublisher publisher) : IBookingNotifications
{
    public Task PublishAsync(string userId, BookingEvent category, BookingPush payload) =>
        publisher.PublishAsync(userId, Map(category), Map(payload));

    public Task PublishToRolesAsync(IEnumerable<string> roles, BookingEvent category, BookingPush payload) =>
        publisher.PublishToRolesAsync(roles, Map(category), Map(payload));

    private static NotificationCategory Map(BookingEvent category) => category switch
    {
        BookingEvent.PaymentReceived => NotificationCategory.PaymentReceived,
        BookingEvent.NoShow => NotificationCategory.NoShow,
        BookingEvent.NewBooking => NotificationCategory.NewBooking,
        BookingEvent.BookingCancelled => NotificationCategory.BookingCancelled,
        BookingEvent.BookingRescheduled => NotificationCategory.BookingRescheduled,
        BookingEvent.ClassReassigned => NotificationCategory.ClassReassigned,
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    private static PushPayload Map(BookingPush payload) => new()
    {
        Title = payload.Title, Body = payload.Body, Icon = payload.Icon,
        Badge = payload.Badge, Url = payload.Url, Tag = payload.Tag
    };
}
