using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Exceptions;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

/// <summary>
/// P4-S02 — Class waitlist + auto-promotion.
///
/// <para>
/// FIFO queue of customers waiting for a seat in a full
/// <see cref="CalendarSession"/>. When a customer cancels (via
/// <see cref="CustomerBookingService.CancelBookingAsync"/>) we attempt
/// to promote the next entry into a <c>RESERVED</c>
/// <see cref="Attendance"/>.
/// </para>
///
/// <para>
/// Default policies (Q4-S02-1A through Q4-S02-6A, approved en bloc):
///   <list type="bullet">
///     <item>Q1A — Promote whenever the cancelled session hasn't yet started.</item>
///     <item>Q2A — Promoted entries land in <c>RESERVED</c> status (no immediate credit deduction).</item>
///     <item>Q3A — Cascade-cancel the promoted client's other ACTIVE waitlist entries.</item>
///     <item>Q4A — Show 1-indexed FIFO position to the customer.</item>
///     <item>Q5A — Entries expire when the underlying session starts.</item>
///     <item>Q6A — Admin uses the existing AdminAddStudentAsync to bypass capacity manually.</item>
///   </list>
/// </para>
///
/// <para>
/// Concurrency model: single-replica deployment. The dec→inc race window
/// in <see cref="TryPromoteNextAsync"/> is microscopic and the worst case
/// (two parallel cancels both promote into one slot) yields an over-by-1
/// session that's visible to admin and easy to resolve manually. Trading
/// that edge case against the simplicity of avoiding a Mongo session
/// transaction is documented in the slice plan as P4-S02-R4.
/// </para>
/// </summary>
public class WaitlistService : IWaitlistService
{
    private readonly IMongoCollection<WaitlistEntry> _entries;
    private readonly IMongoCollection<CalendarSession> _sessions;
    private readonly IMongoCollection<Attendance> _attendances;
    private readonly IEmailService _emailService;
    // P4-S02-Admin: settings service for the EnableWaitlistSystem toggle.
    private readonly ISettingsService _settingsService;

    public WaitlistService(MongoDbContext dbContext, IEmailService emailService, ISettingsService settingsService)
    {
        _entries          = dbContext.GetCollection<WaitlistEntry>("Waitlist");
        _sessions         = dbContext.GetCollection<CalendarSession>("CalendarSessions");
        _attendances      = dbContext.GetCollection<Attendance>("Attendances");
        _emailService     = emailService;
        _settingsService  = settingsService;
    }

    public async Task<WaitlistEntry> JoinAsync(
        string sessionId,
        string clientId,
        string clientName,
        string? clientPhone,
        string? clientEmail,
        string? packageInstanceId,
        string? goals,
        string? equipmentType)
    {
        // P4-S02-Admin: check the global master switch first.
        var settings = await _settingsService.GetAsync();
        if (!settings.EnableWaitlistSystem)
            throw new BusinessRuleException("WAITLIST.DISABLED", "The waitlist feature is currently disabled.");

        var session = await _sessions.Find(s => s.Id == sessionId).FirstOrDefaultAsync()
            ?? throw new NotFoundException("WAITLIST.SESSION_NOT_FOUND", "Session not found.");

        if (session.Status != "SCHEDULED")
            throw new BusinessRuleException("WAITLIST.SESSION_NOT_SCHEDULED", "This session is not available for waitlist.");

        if (session.StartTime <= DateTime.UtcNow)
            throw new BusinessRuleException("WAITLIST.SESSION_STARTED", "This session has already started.");

        // Sanity: don't allow waitlisting an under-capacity session — they should just book.
        if (session.CurrentBookings < session.Capacity)
            throw new BusinessRuleException("WAITLIST.SESSION_NOT_FULL", "This class still has open spots — please book directly.");

        // Don't allow waitlisting if the client already holds an active attendance.
        var existingAttendance = await _attendances.Find(a =>
            a.CalendarSessionId == sessionId &&
            a.ClientId == clientId &&
            a.Status != "CANCELLED" &&
            a.Status != "LATE_CANCEL" &&
            a.Status != "RESCHEDULED").FirstOrDefaultAsync();
        if (existingAttendance != null)
            throw new BusinessRuleException("WAITLIST.ALREADY_BOOKED", "You're already booked for this class.");

        // Idempotency — don't allow duplicate ACTIVE entries for the same client.
        var existingEntry = await _entries.Find(e =>
            e.CalendarSessionId == sessionId &&
            e.ClientId == clientId &&
            e.Status == "ACTIVE").FirstOrDefaultAsync();
        if (existingEntry != null)
            throw new BusinessRuleException("WAITLIST.ALREADY_ON_LIST", "You're already on the waitlist for this class.");

        var entry = new WaitlistEntry
        {
            CalendarSessionId = sessionId,
            ClientId = clientId,
            ClientName = clientName,
            ClientPhone = clientPhone,
            ClientEmail = clientEmail,
            PackageInstanceId = packageInstanceId,
            Goals = goals,
            EquipmentType = equipmentType ?? session.EquipmentType,
            Status = "ACTIVE",
            JoinedAt = DateTime.UtcNow,
        };
        await _entries.InsertOneAsync(entry);
        return entry;
    }

    public async Task<int> GetPositionAsync(string sessionId, string clientId)
    {
        // FIFO position = 1 + count of ACTIVE entries joined before this client's.
        var mine = await _entries.Find(e =>
            e.CalendarSessionId == sessionId &&
            e.ClientId == clientId &&
            e.Status == "ACTIVE").FirstOrDefaultAsync();
        if (mine == null) return 0;

        var ahead = await _entries.CountDocumentsAsync(e =>
            e.CalendarSessionId == sessionId &&
            e.Status == "ACTIVE" &&
            e.JoinedAt < mine.JoinedAt);
        return (int)ahead + 1;
    }

    public async Task<IEnumerable<WaitlistEntry>> GetActiveForSessionAsync(string sessionId)
    {
        return await _entries
            .Find(e => e.CalendarSessionId == sessionId && e.Status == "ACTIVE")
            .SortBy(e => e.JoinedAt)
            .ToListAsync();
    }

    public async Task<IEnumerable<WaitlistEntry>> GetMyActiveAsync(string clientId)
    {
        var mine = await _entries
            .Find(e => e.ClientId == clientId && e.Status == "ACTIVE")
            .ToListAsync();
        if (mine.Count == 0) return Array.Empty<WaitlistEntry>();

        // Sort by underlying session start time (chronological for the customer).
        var sessionIds = mine.Select(e => e.CalendarSessionId).Distinct().ToList();
        var sessions = await _sessions
            .Find(s => sessionIds.Contains(s.Id!))
            .ToListAsync();
        var sessionMap = sessions.ToDictionary(s => s.Id!, s => s.StartTime);

        return mine
            .OrderBy(e => sessionMap.TryGetValue(e.CalendarSessionId, out var dt) ? dt : DateTime.MaxValue);
    }

    public async Task<bool> LeaveAsync(string clientId, string entryId)
    {
        // Ownership-guarded delete (status flip). Returns false if no match — caller renders 404.
        var filter = Builders<WaitlistEntry>.Filter.And(
            Builders<WaitlistEntry>.Filter.Eq(e => e.Id, entryId),
            Builders<WaitlistEntry>.Filter.Eq(e => e.ClientId, clientId),
            Builders<WaitlistEntry>.Filter.Eq(e => e.Status, "ACTIVE"));
        var update = Builders<WaitlistEntry>.Update.Set(e => e.Status, "CANCELLED");
        var result = await _entries.UpdateOneAsync(filter, update);
        return result.ModifiedCount > 0;
    }

    public async Task<Attendance?> TryPromoteNextAsync(string sessionId)
    {
        // P4-S02-Admin: respect the global master switch; if disabled, no-op so
        // callers (CancelBookingAsync, RescheduleBookingAsync) continue safely.
        var settings = await _settingsService.GetAsync();
        if (!settings.EnableWaitlistSystem) return null;

        // Session must still be schedulable AND not yet started (Q4-S02-1A).
        var session = await _sessions.Find(s => s.Id == sessionId).FirstOrDefaultAsync();
        if (session == null) return null;
        if (session.Status != "SCHEDULED") return null;
        if (session.StartTime <= DateTime.UtcNow) return null;

        // FIFO dequeue: oldest ACTIVE entry wins.
        var next = await _entries
            .Find(e => e.CalendarSessionId == sessionId && e.Status == "ACTIVE")
            .SortBy(e => e.JoinedAt)
            .FirstOrDefaultAsync();
        if (next == null) return null;

        // Re-check: caller has just decremented CurrentBookings, so it should be < Capacity.
        // But a race-paranoid extra check is cheap.
        if (session.CurrentBookings >= session.Capacity)
        {
            Console.Error.WriteLine(
                $"[WaitlistService] Promotion skipped for session {sessionId}: CurrentBookings >= Capacity ({session.CurrentBookings}/{session.Capacity}).");
            return null;
        }

        // 1) Create the RESERVED attendance (Q4-S02-2A).
        var attendance = new Attendance
        {
            CalendarSessionId = sessionId,
            ClientId = next.ClientId,
            PackageInstanceId = next.PackageInstanceId,
            Status = "RESERVED",
            BookedAt = DateTime.UtcNow,
            BookingReference = GenerateBookingReference(),
            ClientName = next.ClientName,
            ClientPhone = next.ClientPhone,
            ClientEmail = next.ClientEmail,
            BookingSource = "WAITLIST",
            Goals = next.Goals,
            EquipmentType = next.EquipmentType,
        };
        await _attendances.InsertOneAsync(attendance);

        // 2) Increment session's CurrentBookings.
        await _sessions.UpdateOneAsync(
            s => s.Id == sessionId,
            Builders<CalendarSession>.Update.Inc(s => s.CurrentBookings, 1));

        // 3) Mark the waitlist entry as PROMOTED.
        await _entries.UpdateOneAsync(
            e => e.Id == next.Id,
            Builders<WaitlistEntry>.Update
                .Set(e => e.Status, "PROMOTED")
                .Set(e => e.PromotedAt, DateTime.UtcNow)
                .Set(e => e.PromotedAttendanceId, attendance.Id));

        // 4) Cascade-cancel this client's other ACTIVE entries (Q4-S02-3A).
        //    They got what they wanted; the rest are moot.
        await _entries.UpdateManyAsync(
            Builders<WaitlistEntry>.Filter.And(
                Builders<WaitlistEntry>.Filter.Eq(e => e.ClientId, next.ClientId),
                Builders<WaitlistEntry>.Filter.Eq(e => e.Status, "ACTIVE"),
                Builders<WaitlistEntry>.Filter.Ne(e => e.Id, next.Id)),
            Builders<WaitlistEntry>.Update.Set(e => e.Status, "CANCELLED"));

        // 5) Fire-and-forget email. Failure does not block promotion.
        if (!string.IsNullOrWhiteSpace(next.ClientEmail))
        {
            _ = _emailService.SendWaitlistPromotedAsync(
                next.ClientEmail,
                next.ClientName,
                attendance.BookingReference,
                session.ClassName,
                session.InstructorName,
                session.StartTime,
                session.Format,
                session.EndTime);
        }

        return attendance;
    }

    public async Task<int> CancelAllForSessionAsync(string sessionId)
    {
        var filter = Builders<WaitlistEntry>.Filter.And(
            Builders<WaitlistEntry>.Filter.Eq(e => e.CalendarSessionId, sessionId),
            Builders<WaitlistEntry>.Filter.Eq(e => e.Status, "ACTIVE"));
        var update = Builders<WaitlistEntry>.Update.Set(e => e.Status, "CANCELLED");
        var result = await _entries.UpdateManyAsync(filter, update);
        return (int)result.ModifiedCount;
    }

    private static string GenerateBookingReference()
    {
        var datePart = DateTime.UtcNow.ToString("yyMMdd");
        var randomPart = Random.Shared.Next(1000, 9999);
        return $"SP-{datePart}-{randomPart}";
    }
}
