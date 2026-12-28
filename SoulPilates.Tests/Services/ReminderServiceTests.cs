using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Configuration;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Services;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P3-S08 — ReminderService dispatch + idempotency tests. Six cases
/// covering the contract the background job consumes: window math,
/// status gating, tag-based idempotency, and composite multi-pass
/// behaviour. Uses a real MongoDB container via <see cref="MongoFixture"/>
/// because the filter expressions are non-trivial ($in over IDs +
/// !contains over an array field) and we want to verify against the
/// actual driver, not a mocked LINQ provider.
/// </summary>
[Collection("Mongo")]
public class ReminderServiceTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private CountingEmailService _email = null!;
    private ReminderService _reminderService = null!;

    private static readonly DateTime Now = new(2026, 4, 20, 10, 0, 0, DateTimeKind.Utc);

    public ReminderServiceTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"reminder_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _email = new CountingEmailService();
        _reminderService = new ReminderService(_email, NullLogger<ReminderService>.Instance, new ReminderSchedule(_ctx.Database));
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── Seed helpers ────────────────────────────────────────────────────

    private async Task<string> SeedSessionAsync(DateTime startUtc, string status = "SCHEDULED")
    {
        var sessions = _ctx.GetCollection<CalendarSession>("CalendarSessions");
        var session = new CalendarSession
        {
            Id = ObjectId.GenerateNewId().ToString(),
            StartTime = startUtc,
            EndTime = startUtc.AddHours(1),
            Status = status,
            Format = "GROUP",
            Capacity = 10,
            InstructorId = ObjectId.GenerateNewId().ToString(),
            InstructorName = "Anna",
            ClassBlueprintId = ObjectId.GenerateNewId().ToString(),
            ClassName = "Pilates Mat",
        };
        await sessions.InsertOneAsync(session);
        return session.Id!;
    }

    private async Task<string> SeedAttendanceAsync(
        string sessionId,
        string status = "BOOKED",
        string? email = "client@example.com",
        List<string>? remindersSent = null)
    {
        var attendances = _ctx.GetCollection<Attendance>("Attendances");
        var attendance = new Attendance
        {
            Id = ObjectId.GenerateNewId().ToString(),
            CalendarSessionId = sessionId,
            ClientId = ObjectId.GenerateNewId().ToString(),
            ClientName = "Test Client",
            ClientEmail = email,
            Status = status,
            BookingReference = "SP-TEST-0001",
            RemindersSent = remindersSent ?? new List<string>(),
        };
        await attendances.InsertOneAsync(attendance);
        return attendance.Id!;
    }

    private async Task<Attendance> LoadAttendanceAsync(string id)
    {
        var attendances = _ctx.GetCollection<Attendance>("Attendances");
        return await attendances.Find(a => a.Id == id).FirstAsync();
    }

    // ── Tests ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Sends_24h_reminder_for_unflagged_booking()
    {
        // Session in the 24h window (23.5h ahead): a "tomorrow" reminder
        // should fire exactly once, and the attendance's RemindersSent
        // list should grow by ["24h"].
        var sessionId = await SeedSessionAsync(Now.AddHours(23.5));
        var attendanceId = await SeedAttendanceAsync(sessionId);

        var sent = await _reminderService.SendDueRemindersAsync(Now, CancellationToken.None);

        sent.Should().Be(1);
        _email.ReminderInvocations.Should().HaveCount(1);
        _email.ReminderInvocations[0].Window.Should().Be("24h");
        var attendance = await LoadAttendanceAsync(attendanceId);
        attendance.RemindersSent.Should().BeEquivalentTo(new[] { "24h" });
    }

    [Fact]
    public async Task Skips_already_flagged_booking()
    {
        // Same session position as above, but the attendance already
        // carries the "24h" tag — the next pass MUST skip it.
        // Locks in idempotency, the central invariant of this service.
        var sessionId = await SeedSessionAsync(Now.AddHours(23.5));
        await SeedAttendanceAsync(sessionId, remindersSent: new List<string> { "24h" });

        var sent = await _reminderService.SendDueRemindersAsync(Now, CancellationToken.None);

        sent.Should().Be(0);
        _email.ReminderInvocations.Should().BeEmpty();
    }

    [Fact]
    public async Task Skips_cancelled_attendance()
    {
        // A CANCELLED attendance — even one in the right time window
        // and with no reminders sent — should never receive a reminder.
        // Q3-S08-3 = A: only BOOKED + CHECKED_IN qualify.
        var sessionId = await SeedSessionAsync(Now.AddHours(23.5));
        await SeedAttendanceAsync(sessionId, status: "CANCELLED");

        var sent = await _reminderService.SendDueRemindersAsync(Now, CancellationToken.None);

        sent.Should().Be(0);
    }

    [Fact]
    public async Task Sends_1h_reminder_for_checked_in_attendance()
    {
        // CHECKED_IN client whose class starts in 45 minutes — they're
        // already in the studio for a different reason, or pre-booked
        // back-to-back. Still gets a "your class starts in 1 hour"
        // reminder; useful even when they're on-premises.
        var sessionId = await SeedSessionAsync(Now.AddMinutes(45));
        var attendanceId = await SeedAttendanceAsync(sessionId, status: "CHECKED_IN");

        var sent = await _reminderService.SendDueRemindersAsync(Now, CancellationToken.None);

        sent.Should().Be(1);
        _email.ReminderInvocations[0].Window.Should().Be("1h");
        var attendance = await LoadAttendanceAsync(attendanceId);
        attendance.RemindersSent.Should().BeEquivalentTo(new[] { "1h" });
    }

    [Fact]
    public async Task Window_excludes_sessions_outside_band()
    {
        // Locks in the precise window math. Sessions at the boundaries:
        //   - 25h away: too far for 24h, too far for 1h → skip
        //   - 22h away: too close for 24h (just slipped past), too far
        //     for 1h → skip (this is the gap that hourly cadence
        //     deliberately tolerates because the previous tick caught it)
        //   - 5min away: too close for 1h (inside the 30-min cushion
        //     that prevents "starts in 1 hour" arriving 5 min before)
        var s25h = await SeedSessionAsync(Now.AddHours(25));
        var s22h = await SeedSessionAsync(Now.AddHours(22));
        var sTooClose = await SeedSessionAsync(Now.AddMinutes(5));
        await SeedAttendanceAsync(s25h);
        await SeedAttendanceAsync(s22h);
        await SeedAttendanceAsync(sTooClose);

        var sent = await _reminderService.SendDueRemindersAsync(Now, CancellationToken.None);

        sent.Should().Be(0);
    }

    [Fact]
    public async Task Two_pass_sends_independent_tags_for_same_attendance()
    {
        // Composite idempotency case. Same attendance receives both
        // reminders across two ticks, separated by 22h+ of simulated
        // time advancement. End state: RemindersSent = ["24h", "1h"].
        // Also implicitly verifies that the "24h" tag from the first
        // pass doesn't prevent the "1h" tag from the second pass —
        // the !contains filter is per-tag, not all-or-nothing.
        var sessionStart = Now.AddHours(23.5);
        var sessionId = await SeedSessionAsync(sessionStart);
        var attendanceId = await SeedAttendanceAsync(sessionId);

        // First pass at Now → 24h tag.
        await _reminderService.SendDueRemindersAsync(Now, CancellationToken.None);

        // Advance the wall clock so the session is now 45 minutes away.
        // The service uses the parameter clock, not DateTime.UtcNow, so
        // we don't need any clock stub — just pass a different `now`.
        var laterNow = sessionStart.AddMinutes(-45);
        await _reminderService.SendDueRemindersAsync(laterNow, CancellationToken.None);

        _email.ReminderInvocations.Select(i => i.Window).Should()
            .BeEquivalentTo(new[] { "24h", "1h" }, options => options.WithStrictOrdering());

        var attendance = await LoadAttendanceAsync(attendanceId);
        attendance.RemindersSent.Should().BeEquivalentTo(new[] { "24h", "1h" });
    }
}

/// <summary>
/// Fake <see cref="IEmailService"/> that records every reminder
/// invocation for assertion. The other email methods are no-ops
/// because the reminder tests never exercise them; if a future case
/// does, swap to a richer fake.
/// </summary>
internal sealed class CountingEmailService : IEmailService
{
    public record ReminderInvocation(string Email, string Window, string BookingReference);
    public List<ReminderInvocation> ReminderInvocations { get; } = new();

    public Task SendGuestBookingConfirmationAsync(string toEmail, string clientName, string bookingReference,
        string className, string instructorName, DateTime classTime, string format,
        string? guestPhone = null, DateTime? endTime = null) => Task.CompletedTask;

    public Task SendBookingConfirmationAsync(string toEmail, string clientName, string bookingReference,
        string className, string instructorName, DateTime classTime, string format,
        DateTime? endTime = null) => Task.CompletedTask;

    public Task SendClassCancelledAsync(string toEmail, string clientName, string className, DateTime classTime)
        => Task.CompletedTask;

    public Task SendClassReminderAsync(string toEmail, string clientName, string bookingReference,
        string className, string instructorName, DateTime classTime, string format,
        DateTime? endTime, string reminderWindow)
    {
        ReminderInvocations.Add(new ReminderInvocation(toEmail, reminderWindow, bookingReference));
        return Task.CompletedTask;
    }

    public Task SendVerificationEmailAsync(string toEmail, string fullName, string token) => Task.CompletedTask;

    public Task SendReceiptAsync(string toEmail, string clientName, InvoiceReceiptModel receipt, byte[] pdfBytes)
        => Task.CompletedTask;

    public Task SendWaitlistPromotedAsync(string toEmail, string clientName, string bookingReference,
        string className, string instructorName, DateTime classTime, string format,
        DateTime? endTime) => Task.CompletedTask;

    public Task SendGenericAsync(string toEmail, string subject, string heading, string bodyText,
        string? ctaUrl = null, string? ctaLabel = null) => Task.CompletedTask;
    public Task SendPasswordResetEmailAsync(string toEmail, string fullName, string token) => Task.CompletedTask;
    public Task SendActivationEmailAsync(string toEmail, string fullName, string token) => Task.CompletedTask;
    public Task SendReviewRequestAsync(string toEmail, string clientName) => Task.CompletedTask;
    public Task SendBirthdayEmailAsync(string toEmail, string clientName) => Task.CompletedTask;
    public Task SendVipEmailAsync(string toEmail, string clientName) => Task.CompletedTask;
    public Task SendSuperVipEmailAsync(string toEmail, string clientName) => Task.CompletedTask;
}
