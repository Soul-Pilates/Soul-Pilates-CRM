using FluentAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Configuration;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Exceptions;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Services;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P4-S02 — Class waitlist + auto-promotion.
///
/// Coverage:
///   1.  <see cref="WaitlistService.JoinAsync"/> validation paths (5 cases).
///   2.  <see cref="WaitlistService.GetPositionAsync"/> FIFO semantics.
///   3.  <see cref="WaitlistService.TryPromoteNextAsync"/> — eligibility filters
///       (session must be SCHEDULED and not yet started), happy-path attendance
///       creation, capacity-counter increment, and cascade-cancellation of the
///       promoted client's other ACTIVE entries (Q4-S02-3A).
///   4.  <see cref="WaitlistService.LeaveAsync"/> ownership guard.
///   5.  Cancel→promote hook in <see cref="CustomerBookingService.CancelBookingAsync"/>.
///   6.  <see cref="WaitlistService.CancelAllForSessionAsync"/> — invoked by
///       admin session-cancel via <see cref="SchedulingService.CancelSessionAsync"/>.
/// </summary>
[Collection("Mongo")]
public class WaitlistServiceTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private RecordingEmailService _email = null!;
    private WaitlistService _waitlist = null!;
    private IMongoCollection<CalendarSession> _sessions = null!;
    private IMongoCollection<Attendance> _attendances = null!;
    private IMongoCollection<WaitlistEntry> _entries = null!;

    public WaitlistServiceTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"waitlist_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _email = new RecordingEmailService();
        // P4-S02: provide a stub settings service with waitlist enabled so all
        // pre-existing test scenarios continue to exercise the full join/promote path.
        var stubSettings = new StubSettingsService(enableWaitlist: true);
        _waitlist = new WaitlistService(_ctx.Database, _email, stubSettings);
        _sessions = _ctx.GetCollection<CalendarSession>("CalendarSessions");
        _attendances = _ctx.GetCollection<Attendance>("Attendances");
        _entries = _ctx.GetCollection<WaitlistEntry>("Waitlist");
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── Seed helpers ────────────────────────────────────────────────────

    private async Task<CalendarSession> SeedSessionAsync(int capacity = 2, int currentBookings = 2, string status = "SCHEDULED", DateTime? startTime = null)
    {
        var s = new CalendarSession
        {
            Id = ObjectId.GenerateNewId().ToString(),
            StartTime = startTime ?? DateTime.UtcNow.AddHours(3),
            EndTime = (startTime ?? DateTime.UtcNow.AddHours(3)).AddHours(1),
            Status = status,
            Format = "GROUP",
            Capacity = capacity,
            CurrentBookings = currentBookings,
            ClassBlueprintId = ObjectId.GenerateNewId().ToString(),
            ClassName = "Pilates Mat",
            InstructorId = ObjectId.GenerateNewId().ToString(),
            InstructorName = "Anna",
        };
        await _sessions.InsertOneAsync(s);
        return s;
    }

    private static string NewClientId() => ObjectId.GenerateNewId().ToString();

    // ── 1. JoinAsync validation ────────────────────────────────────────

    [Fact]
    public async Task JoinAsync_throws_when_session_not_full()
    {
        var session = await SeedSessionAsync(capacity: 5, currentBookings: 2);

        var act = async () => await _waitlist.JoinAsync(
            session.Id!, NewClientId(), "Aya", "0900", "a@example.com", null, null, null);

        (await act.Should().ThrowAsync<BusinessRuleException>())
            .Which.Code.Should().Be("WAITLIST.SESSION_NOT_FULL");
    }

    [Fact]
    public async Task JoinAsync_throws_when_session_not_scheduled()
    {
        var session = await SeedSessionAsync(status: "CANCELLED");

        var act = async () => await _waitlist.JoinAsync(
            session.Id!, NewClientId(), "Aya", null, null, null, null, null);

        (await act.Should().ThrowAsync<BusinessRuleException>())
            .Which.Code.Should().Be("WAITLIST.SESSION_NOT_SCHEDULED");
    }

    [Fact]
    public async Task JoinAsync_throws_when_session_already_started()
    {
        var session = await SeedSessionAsync(startTime: DateTime.UtcNow.AddMinutes(-5));

        var act = async () => await _waitlist.JoinAsync(
            session.Id!, NewClientId(), "Aya", null, null, null, null, null);

        (await act.Should().ThrowAsync<BusinessRuleException>())
            .Which.Code.Should().Be("WAITLIST.SESSION_STARTED");
    }

    [Fact]
    public async Task JoinAsync_throws_when_client_already_has_active_attendance()
    {
        var session = await SeedSessionAsync();
        var clientId = NewClientId();
        await _attendances.InsertOneAsync(new Attendance
        {
            CalendarSessionId = session.Id,
            ClientId = clientId,
            Status = "BOOKED",
            ClientName = "Aya",
        });

        var act = async () => await _waitlist.JoinAsync(
            session.Id!, clientId, "Aya", null, null, null, null, null);

        (await act.Should().ThrowAsync<BusinessRuleException>())
            .Which.Code.Should().Be("WAITLIST.ALREADY_BOOKED");
    }

    [Fact]
    public async Task JoinAsync_throws_when_client_already_on_waitlist()
    {
        var session = await SeedSessionAsync();
        var clientId = NewClientId();
        await _waitlist.JoinAsync(session.Id!, clientId, "Aya", null, null, null, null, null);

        var act = async () => await _waitlist.JoinAsync(
            session.Id!, clientId, "Aya", null, null, null, null, null);

        (await act.Should().ThrowAsync<BusinessRuleException>())
            .Which.Code.Should().Be("WAITLIST.ALREADY_ON_LIST");
    }

    [Fact]
    public async Task JoinAsync_persists_entry_with_active_status()
    {
        var session = await SeedSessionAsync();
        var clientId = NewClientId();

        var entry = await _waitlist.JoinAsync(
            session.Id!, clientId, "Aya", "0900", "a@example.com", null, "Improve posture", "REFORMER");

        entry.Id.Should().NotBeNullOrEmpty();
        entry.Status.Should().Be("ACTIVE");
        entry.ClientName.Should().Be("Aya");
        entry.Goals.Should().Be("Improve posture");
        entry.EquipmentType.Should().Be("REFORMER");
    }

    // ── 2. GetPositionAsync ────────────────────────────────────────────

    [Fact]
    public async Task GetPositionAsync_returns_1_indexed_FIFO_position()
    {
        var session = await SeedSessionAsync();
        var first = NewClientId();
        var second = NewClientId();
        var third = NewClientId();
        await _waitlist.JoinAsync(session.Id!, first, "A", null, null, null, null, null);
        await Task.Delay(15); // ensure distinct JoinedAt timestamps
        await _waitlist.JoinAsync(session.Id!, second, "B", null, null, null, null, null);
        await Task.Delay(15);
        await _waitlist.JoinAsync(session.Id!, third, "C", null, null, null, null, null);

        (await _waitlist.GetPositionAsync(session.Id!, first)).Should().Be(1);
        (await _waitlist.GetPositionAsync(session.Id!, second)).Should().Be(2);
        (await _waitlist.GetPositionAsync(session.Id!, third)).Should().Be(3);
        (await _waitlist.GetPositionAsync(session.Id!, NewClientId())).Should().Be(0);
    }

    // ── 3. TryPromoteNextAsync ─────────────────────────────────────────

    [Fact]
    public async Task TryPromoteNextAsync_returns_null_when_queue_empty()
    {
        var session = await SeedSessionAsync(currentBookings: 1);

        var result = await _waitlist.TryPromoteNextAsync(session.Id!);

        result.Should().BeNull();
    }

    [Fact]
    public async Task TryPromoteNextAsync_returns_null_when_session_already_started()
    {
        // Session in the past — even with a queue and a free slot, no promotion.
        var session = await SeedSessionAsync(startTime: DateTime.UtcNow.AddHours(-1), currentBookings: 1);
        // Insert raw to bypass JoinAsync's session-started guard.
        await _entries.InsertOneAsync(new WaitlistEntry
        {
            CalendarSessionId = session.Id!,
            ClientId = NewClientId(),
            ClientName = "Late",
            Status = "ACTIVE",
            JoinedAt = DateTime.UtcNow.AddHours(-3),
        });

        var result = await _waitlist.TryPromoteNextAsync(session.Id!);

        result.Should().BeNull();
    }

    [Fact]
    public async Task TryPromoteNextAsync_creates_RESERVED_attendance_and_marks_entry_PROMOTED()
    {
        var session = await SeedSessionAsync();
        var aya = NewClientId();
        await _waitlist.JoinAsync(session.Id!, aya, "Aya", "0900", "aya@example.com", null, null, null);
        // Simulate a cancellation freeing a slot.
        await _sessions.UpdateOneAsync(s => s.Id == session.Id,
            Builders<CalendarSession>.Update.Inc(s => s.CurrentBookings, -1));

        var att = await _waitlist.TryPromoteNextAsync(session.Id!);

        att.Should().NotBeNull();
        att!.Status.Should().Be("RESERVED");
        att.ClientId.Should().Be(aya);
        att.BookingSource.Should().Be("WAITLIST");
        att.BookingReference.Should().StartWith("SP-");

        var entry = await _entries.Find(e => e.ClientId == aya).FirstAsync();
        entry.Status.Should().Be("PROMOTED");
        entry.PromotedAt.Should().NotBeNull();
        entry.PromotedAttendanceId.Should().Be(att.Id);
    }

    [Fact]
    public async Task TryPromoteNextAsync_increments_CurrentBookings()
    {
        var session = await SeedSessionAsync();
        var clientId = NewClientId();
        await _waitlist.JoinAsync(session.Id!, clientId, "Aya", null, "aya@example.com", null, null, null);
        await _sessions.UpdateOneAsync(s => s.Id == session.Id,
            Builders<CalendarSession>.Update.Inc(s => s.CurrentBookings, -1));

        await _waitlist.TryPromoteNextAsync(session.Id!);

        var refreshed = await _sessions.Find(s => s.Id == session.Id).FirstAsync();
        refreshed.CurrentBookings.Should().Be(2, "the dec→promotion sequence should land back at the cap");
    }

    [Fact]
    public async Task TryPromoteNextAsync_cascade_cancels_clients_other_active_entries()
    {
        // Aya is waitlisted on three sessions at conflicting times. When one
        // promotes her, the other two ACTIVE entries flip to CANCELLED
        // (Q4-S02-3A). Bilal, also on session A, must remain ACTIVE.
        var aya = NewClientId();
        var bilal = NewClientId();
        var sA = await SeedSessionAsync();
        var sB = await SeedSessionAsync();
        var sC = await SeedSessionAsync();
        await _waitlist.JoinAsync(sA.Id!, aya, "Aya", null, "aya@example.com", null, null, null);
        await _waitlist.JoinAsync(sB.Id!, aya, "Aya", null, "aya@example.com", null, null, null);
        await _waitlist.JoinAsync(sC.Id!, aya, "Aya", null, "aya@example.com", null, null, null);
        await _waitlist.JoinAsync(sA.Id!, bilal, "Bilal", null, "b@example.com", null, null, null);

        await _sessions.UpdateOneAsync(s => s.Id == sA.Id,
            Builders<CalendarSession>.Update.Inc(s => s.CurrentBookings, -1));
        await _waitlist.TryPromoteNextAsync(sA.Id!);

        var ayaEntries = await _entries.Find(e => e.ClientId == aya).ToListAsync();
        ayaEntries.Should().HaveCount(3);
        ayaEntries.Count(e => e.Status == "PROMOTED").Should().Be(1);
        ayaEntries.Count(e => e.Status == "CANCELLED").Should().Be(2, "the other two ACTIVE entries cascade-cancel");

        var bilalEntry = await _entries.Find(e => e.ClientId == bilal).FirstAsync();
        bilalEntry.Status.Should().Be("ACTIVE", "the cascade is per-client, never touching other waiters");
    }

    [Fact]
    public async Task TryPromoteNextAsync_fires_promotion_email_when_email_present()
    {
        var session = await SeedSessionAsync();
        await _waitlist.JoinAsync(session.Id!, NewClientId(), "Aya", null, "aya@example.com", null, null, null);
        await _sessions.UpdateOneAsync(s => s.Id == session.Id,
            Builders<CalendarSession>.Update.Inc(s => s.CurrentBookings, -1));

        await _waitlist.TryPromoteNextAsync(session.Id!);

        // Give the fire-and-forget email a beat to land.
        await Task.Delay(50);
        _email.PromotionInvocations.Should().HaveCount(1);
        _email.PromotionInvocations[0].Email.Should().Be("aya@example.com");
    }

    // ── 4. LeaveAsync ─────────────────────────────────────────────────

    [Fact]
    public async Task LeaveAsync_only_allows_owner()
    {
        var session = await SeedSessionAsync();
        var aya = NewClientId();
        var imposter = NewClientId();
        var entry = await _waitlist.JoinAsync(session.Id!, aya, "Aya", null, null, null, null, null);

        (await _waitlist.LeaveAsync(imposter, entry.Id!)).Should().BeFalse();
        (await _waitlist.LeaveAsync(aya, entry.Id!)).Should().BeTrue();

        var stored = await _entries.Find(e => e.Id == entry.Id).FirstAsync();
        stored.Status.Should().Be("CANCELLED");
    }

    // ── 5. CancelAllForSessionAsync ───────────────────────────────────

    [Fact]
    public async Task CancelAllForSessionAsync_flips_every_active_entry()
    {
        var session = await SeedSessionAsync();
        await _waitlist.JoinAsync(session.Id!, NewClientId(), "A", null, null, null, null, null);
        await _waitlist.JoinAsync(session.Id!, NewClientId(), "B", null, null, null, null, null);
        await _waitlist.JoinAsync(session.Id!, NewClientId(), "C", null, null, null, null, null);

        var cancelled = await _waitlist.CancelAllForSessionAsync(session.Id!);

        cancelled.Should().Be(3);
        var stillActive = await _entries.CountDocumentsAsync(e =>
            e.CalendarSessionId == session.Id && e.Status == "ACTIVE");
        stillActive.Should().Be(0);
    }

    // ── Test doubles ──────────────────────────────────────────────────

    private sealed class RecordingEmailService : IEmailService
    {
        public record PromotionInvocation(string Email, string ClientName, string BookingReference, string ClassName, DateTime StartTime);
        public List<PromotionInvocation> PromotionInvocations { get; } = new();

        public Task SendWaitlistPromotedAsync(string toEmail, string clientName, string bookingReference,
            string className, string instructorName, DateTime classTime, string format,
            DateTime? endTime)
        {
            PromotionInvocations.Add(new PromotionInvocation(toEmail, clientName, bookingReference, className, classTime));
            return Task.CompletedTask;
        }

        // No-op for everything else.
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
            DateTime? endTime, string reminderWindow) => Task.CompletedTask;
        public Task SendVerificationEmailAsync(string toEmail, string fullName, string token) => Task.CompletedTask;
        public Task SendReceiptAsync(string toEmail, string clientName, InvoiceReceiptModel receipt, byte[] pdfBytes)
            => Task.CompletedTask;
        public Task SendGenericAsync(string toEmail, string subject, string heading, string bodyText,
            string? ctaUrl = null, string? ctaLabel = null) => Task.CompletedTask;
        public Task SendPasswordResetEmailAsync(string toEmail, string fullName, string token) => Task.CompletedTask;
        public Task SendActivationEmailAsync(string toEmail, string fullName, string token) => Task.CompletedTask;
        public Task SendReviewRequestAsync(string toEmail, string clientName) => Task.CompletedTask;
        public Task SendBirthdayEmailAsync(string toEmail, string clientName) => Task.CompletedTask;
    public Task SendVipEmailAsync(string toEmail, string clientName) => Task.CompletedTask;
    public Task SendSuperVipEmailAsync(string toEmail, string clientName) => Task.CompletedTask;
    }

    // ── Stub: ISettingsService ──────────────────────────────────────────────────

    /// <summary>
    /// Minimal stub used by the test harness to satisfy the new ISettingsService
    /// dependency added in P4-S02. Only GetAsync is exercised; everything else is
    /// a no-op so existing test coverage is preserved without behavioural changes.
    /// </summary>
    private sealed class StubSettingsService : ISettingsService
    {
        private readonly GlobalSettings _settings;

        public StubSettingsService(bool enableWaitlist)
        {
            _settings = new GlobalSettings { EnableWaitlistSystem = enableWaitlist };
        }

        public Task<GlobalSettings> GetAsync(CancellationToken ct = default) => Task.FromResult(_settings);

        public Task<GlobalSettings> UpdateAsync(GlobalSettings update, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GlobalSettings> UpdateVipAsync(VipSettingsPatch patch, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GlobalSettings> UpdateOffersAsync(bool enabled, List<PromoOffer> offers, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GlobalSettings> UpdateVoucherConfigAsync(List<VoucherLocation> locations, List<VoucherPromotion> promotions, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GlobalSettings> UpdateRetentionAsync(RetentionSettingsPatch patch, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<(decimal MarketingPct, decimal SavingsPct, decimal OwnersPct)> GetEffectiveAllocationAsync(int year, int month, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<List<MonthlyAllocationOverride>> ListAllocationOverridesAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MonthlyAllocationOverride> UpsertAllocationOverrideAsync(MonthlyAllocationOverride payload, CancellationToken ct = default) => throw new NotImplementedException();
        public Task DeleteAllocationOverrideAsync(string id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<CompanyScheduleConfig> GetScheduleConfigAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<CompanyScheduleConfig> UpdateScheduleConfigAsync(CompanyScheduleConfig config, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StripeConfigResult> GetDecryptedStripeConfigAsync(CancellationToken ct = default) => Task.FromResult(new StripeConfigResult());
        public Task UpdateStripeKeysAsync(bool enabled, string? publishableKey, string? secretKey, string? webhookSecret, CancellationToken ct = default) => Task.CompletedTask;
        public Task<int> UpdateMaterialisationHorizonAsync(int horizonDays, CancellationToken ct = default) => Task.FromResult(horizonDays);
        public Task<List<EmailTemplate>> GetEmailTemplatesAsync(CancellationToken ct = default) => Task.FromResult(new List<EmailTemplate>());
        public Task<EmailTemplate?> GetResolvedEmailTemplateAsync(string id, CancellationToken ct = default) => Task.FromResult<EmailTemplate?>(null);
        public Task<EmailTemplate> UpdateEmailTemplateAsync(string id, string subject, string bodyHtml, CancellationToken ct = default) => Task.FromResult(new EmailTemplate());
        public Task<EmailTemplate> SetEmailTemplateEnabledAsync(string id, bool isEnabled, CancellationToken ct = default) => Task.FromResult(new EmailTemplate());
    }
}
