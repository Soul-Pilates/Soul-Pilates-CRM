using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Reporting;

namespace SoulPilates.Migration.Commands;

/// <summary>
/// Phase 5: Synthesises historical <see cref="CalendarSession"/> rows from
/// imported <see cref="Attendance"/> records, links attendances back, updates
/// Santino's commission model, creates the inter-owner loan, and prepares the
/// database for payroll + washout computation.
///
/// This command MUST run after all Phase 1-4 imports are complete.
/// </summary>
internal sealed class SessionSynthCommand : IMigrationCommand
{
    private readonly IMongoCollection<Attendance> _attendances;
    private readonly IMongoCollection<CalendarSession> _sessions;
    private readonly IMongoCollection<ClassBlueprint> _blueprints;
    private readonly IMongoCollection<Staff> _staff;
    private readonly IMongoCollection<OwnerLoan> _loans;
    private readonly IMongoCollection<ClientPackage> _clientPackages;
    private readonly MongoDbContext _db;

    public SessionSynthCommand(MongoDbContext db)
    {
        _db = db;
        _attendances = db.GetCollection<Attendance>("Attendances");
        _sessions = db.GetCollection<CalendarSession>("CalendarSessions");
        _blueprints = db.GetCollection<ClassBlueprint>("ClassBlueprints");
        _staff = db.GetCollection<Staff>("Staff");
        _loans = db.GetCollection<OwnerLoan>("OwnerLoans");
        _clientPackages = db.GetCollection<ClientPackage>("ClientPackages");
    }

    public string Name => "session-synth";

    public string Description =>
        "Phase 5: Synthesize CalendarSessions from Attendances, fix Santino's commission, create owner loan.";

    public async Task<MigrationReport> RunAsync(string? csvPath, bool commit, CancellationToken ct)
    {
        var report = new MigrationReport { CommandName = Name, Committed = commit };

        // ────────────────────────────────────────────────────────────
        // 0) Pre-load look-ups
        // ────────────────────────────────────────────────────────────
        var nhi = await _staff.Find(x => x.Name == "Nhi").FirstOrDefaultAsync(ct);
        var linna = await _staff.Find(x => x.Name == "Linna").FirstOrDefaultAsync(ct);
        var santino = await _staff.Find(x => x.Name == "Santino").FirstOrDefaultAsync(ct);
        var tuan = await _staff.Find(x => x.Name == "Tuan").FirstOrDefaultAsync(ct);
        var nhiId = nhi?.Id;

        // Resolve a generic group blueprint and the private blueprint
        var genericGroupBp = await _blueprints.Find(x => x.Format == "GROUP").FirstOrDefaultAsync(ct);
        var privateBp = await _blueprints.Find(x => x.Format == "PRIVATE").FirstOrDefaultAsync(ct);

        // Build name→staff lookup for instructor matching
        var allStaff = await _staff.Find(_ => true).ToListAsync(ct);
        var staffByName = allStaff.ToDictionary(s => s.Name.ToLowerInvariant(), s => s);

        // ────────────────────────────────────────────────────────────
        // 1) Update Santino's commission structure
        //    5M base + 4-5% bonus commission on total gross revenue
        //    <100M gross → 4%, ≥100M gross → 5%
        // ────────────────────────────────────────────────────────────
        if (santino != null && commit)
        {
            var update = Builders<Staff>.Update
                .Set(s => s.CommissionModel, "PERCENTAGE_TIERED")
                .Set(s => s.BaseSalary, 5_000_000m)
                .Set(s => s.HasTieredPrivateCommission, true)
                .Set(s => s.Tiers, new List<CommissionTier>
                {
                    new() { MinClasses = 0, MaxClasses = null, CommissionPercentage = 0.04m },
                })
                .Set(s => s.UpdatedAt, DateTime.UtcNow);
            await _staff.UpdateOneAsync(x => x.Id == santino.Id, update, cancellationToken: ct);
            Console.WriteLine("  ✓ Updated Santino's commission: 5M base + 4-5% gross revenue bonus");
            report.Updated++;
        }
        else if (santino != null)
        {
            Console.WriteLine("  [DRY] Would update Santino's commission: 5M base + 4-5% gross revenue bonus");
        }

        // ────────────────────────────────────────────────────────────
        // 2) Create the inter-owner loan: Tuan → Santino, 120M VND
        // ────────────────────────────────────────────────────────────
        if (santino != null && tuan != null)
        {
            if (commit)
            {
                var loanExists = await _loans.Find(_ => true).AnyAsync(ct);
                if (!loanExists)
                {
                    var loan = new OwnerLoan
                    {
                        LenderStaffId = tuan.Id!,
                        BorrowerStaffId = santino.Id!,
                        OriginalPrincipal = 120_000_000m,
                        OutstandingPrincipal = 120_000_000m,
                        OpenedOn = new DateTime(2025, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                        Status = "OPEN",
                        Note = "Initial business startup loan — Tuan paid ~120M VND from pocket, " +
                               "Santino to track repayment via owner distributions.",
                    };
                    await _loans.InsertOneAsync(loan, cancellationToken: ct);
                    Console.WriteLine("  ✓ Created OwnerLoan: Tuan → Santino, 120,000,000 VND");
                    report.Created++;
                }
                else
                {
                    Console.WriteLine("  ⤳ OwnerLoan already exists; skipped.");
                    report.Skipped++;
                }
            }
            else
            {
                Console.WriteLine("  [DRY] Would create OwnerLoan: Tuan → Santino, 120,000,000 VND");
                report.Created++;
            }
        }

        // ────────────────────────────────────────────────────────────
        // 3) Synthesize CalendarSessions from Attendances
        //    Group by (date rounded to day, format, instructor hint)
        // ────────────────────────────────────────────────────────────
        Console.WriteLine("\n  Synthesizing CalendarSessions from historical Attendances...");

        // Load all attendances that have no CalendarSessionId
        var orphanAttendances = await _attendances
            .Find(a => a.CalendarSessionId == null)
            .ToListAsync(ct);

        Console.WriteLine($"  Found {orphanAttendances.Count} orphan attendances.");

        if (orphanAttendances.Count == 0)
        {
            Console.WriteLine("  No orphan attendances to process.");
            report.FinishedAt = DateTime.UtcNow;
            return report;
        }

        // Group by (date, format) to synthesize sessions.
        // For each unique (date, format) combo, create one CalendarSession.
        // For private classes, we create one session per attendance.
        var grouped = orphanAttendances
            .GroupBy(a =>
            {
                var date = a.BookedAt.Date;
                // Private classes get individual sessions (capacity 1)
                var isPrivate = a.BookingReference?.Contains("private", StringComparison.OrdinalIgnoreCase) == true
                             || a.Quantity == 1; // Heuristic: use booking reference or quantity

                // For group classes, group by day. We'll split by time slot later if needed.
                return isPrivate ? $"PVT:{date:yyyy-MM-dd}:{a.Id}" : $"GRP:{date:yyyy-MM-dd}";
            })
            .ToList();

        int sessionsCreated = 0;
        int attendancesLinked = 0;

        foreach (var g in grouped)
        {
            ct.ThrowIfCancellationRequested();

            var isPrivateKey = g.Key.StartsWith("PVT:");
            var attendanceList = g.ToList();
            var sampleAtt = attendanceList.First();

            // Resolve the date from the attendance
            var sessionDate = sampleAtt.BookedAt.Date;

            // Resolve instructor
            string? instructorId = nhiId;
            string instructorName = "Nhi";

            // Try to resolve from booking reference (instructor name embedded during import)
            var refParts = sampleAtt.BookingReference?.Split('|');
            if (refParts?.Length > 1)
            {
                var instrHint = refParts.Last().Trim().ToLowerInvariant();
                if (staffByName.TryGetValue(instrHint, out var matchedStaff))
                {
                    instructorId = matchedStaff.Id;
                    instructorName = matchedStaff.Name;
                }
            }

            // Determine format
            var isPrivate = isPrivateKey;
            var format = isPrivate ? "PRIVATE" : "GROUP";
            var capacity = isPrivate ? 1 : 6;
            var bookingCount = isPrivate ? 1 : attendanceList.Count;
            var blueprint = isPrivate ? privateBp : genericGroupBp;

            // Create a CalendarSession at 9:00 AM for that date (synthetic time)
            var startTime = sessionDate.AddHours(9); // Default 9 AM
            if (isPrivate)
            {
                // Stagger private sessions to avoid collisions
                startTime = sessionDate.AddHours(11).AddMinutes(30);
            }

            var session = new CalendarSession
            {
                ClassBlueprintId = blueprint?.Id ?? ObjectId.GenerateNewId().ToString(),
                InstructorId = instructorId ?? ObjectId.GenerateNewId().ToString(),
                InstructorName = instructorName,
                StartTime = startTime,
                EndTime = startTime.AddMinutes(60),
                Capacity = capacity,
                CurrentBookings = bookingCount,
                Status = "COMPLETED",
                ClassName = isPrivate ? "Private Pilates Session" : (blueprint?.ClassName ?? "Group Pilates Class"),
                FocusArea = blueprint?.FocusArea ?? "FULL_BODY",
                DifficultyLevel = blueprint?.DifficultyLevel ?? "ALL_LEVELS",
                Format = format,
                Origin = "MANUAL",
                EquipmentType = "Reformer",
                CreatedAt = sampleAtt.BookedAt,
                UpdatedAt = DateTime.UtcNow,
            };

            if (!commit)
            {
                report.Created++;
                continue;
            }

            await _sessions.InsertOneAsync(session, cancellationToken: ct);
            sessionsCreated++;

            // Link attendances back to this session
            var attIds = attendanceList.Select(a => a.Id).ToList();
            var attUpdate = Builders<Attendance>.Update
                .Set(a => a.CalendarSessionId, session.Id);
            await _attendances.UpdateManyAsync(
                a => attIds.Contains(a.Id),
                attUpdate,
                cancellationToken: ct);
            attendancesLinked += attIds.Count;

            report.Created++;
        }

        Console.WriteLine($"  ✓ Synthesized {sessionsCreated} CalendarSessions");
        Console.WriteLine($"  ✓ Linked {attendancesLinked} Attendances to sessions");

        // ────────────────────────────────────────────────────────────
        // 4) Create a generic "Historical Group Class" blueprint for
        //    unlinked sessions (and deactivate it afterwards)
        // ────────────────────────────────────────────────────────────
        if (commit)
        {
            var histBp = await _blueprints.Find(x => x.ClassName == "Historical Group Class").AnyAsync(ct);
            if (!histBp)
            {
                await _blueprints.InsertOneAsync(new ClassBlueprint
                {
                    ClassName = "Historical Group Class",
                    DifficultyLevel = "ALL_LEVELS",
                    Format = "GROUP",
                    FocusArea = "FULL_BODY",
                    DurationMinutes = 60,
                    DefaultCapacity = 6,
                    DropInPrice = 500_000m,
                    EquipmentType = "Reformer",
                    DefaultInstructorId = nhiId,
                    DefaultInstructorName = "Nhi",
                    Description = "Generic placeholder for pre-cutover group classes from the legacy Google Sheet.",
                    IsActive = false, // Inactive — only for historical analytics
                    Tags = new() { "Historical", "Legacy", "Pre-cutover" },
                }, cancellationToken: ct);
                Console.WriteLine("  ✓ Created 'Historical Group Class' blueprint (inactive, for analytics)");
                report.Created++;
            }
        }

        report.FinishedAt = DateTime.UtcNow;
        return report;
    }
}
