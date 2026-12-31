namespace SoulPilates.Modules.Scheduling.Contracts;

public interface IBookingPayments
{
    Task<IAsyncDisposable> TakeAsync(string scope);
    Task EnsureMovableAsync(string attendanceId);
    decimal DuoAwareTotal(string? format, decimal dropIn, int seats, decimal privateDuoPrice);
}

public interface IInstructorPayout
{
    decimal ResolveHeadcountPayout(Staff.Contracts.Staff instructor, int students, bool isPrivate);
    decimal ResolvePrivateCommissionRate(Staff.Contracts.Staff instructor, int classCount);
}
