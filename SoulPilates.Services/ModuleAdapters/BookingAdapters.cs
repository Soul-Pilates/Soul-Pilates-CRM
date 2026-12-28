using SoulPilates.Core.Interfaces;
using SoulPilates.Core.Notifications;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

internal sealed class BookingPayments(MongoDbContext db) : IBookingPayments
{
    public async Task<IAsyncDisposable> TakeAsync(string scope) => await PaymentLock.TakeAsync(db, scope);
    public Task EnsureMovableAsync(string attendanceId) => PaymentLock.EnsureMovableAsync(db, attendanceId);
    public decimal DuoAwareTotal(string? format, decimal dropIn, int seats, decimal privateDuoPrice) =>
        PaymentService.DuoAwareTotal(format, dropIn, seats, privateDuoPrice);
}

internal sealed class InstructorPayout : IInstructorPayout
{
    public decimal ResolveHeadcountPayout(Staff instructor, int students, bool isPrivate) =>
        PayrollService.ResolveHeadcountPayout(instructor, students, isPrivate);
    public decimal ResolvePrivateCommissionRate(Staff instructor, int classCount) =>
        PayrollService.ResolvePrivateCommissionRate(instructor, classCount);
}

internal sealed class BookingNotifications(INotificationPublisher publisher) : IBookingNotifications
{
    public Task PublishAsync(string userId, BookingEvent category, BookingPush payload) =>
        publisher.PublishAsync(userId, Map(category), Map(payload));

    public Task PublishToRolesAsync(IEnumerable<string> roles, BookingEvent category, BookingPush payload) =>
        publisher.PublishToRolesAsync(roles, Map(category), Map(payload));

    private static NotificationCategory Map(BookingEvent category) => category switch
    {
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
