using MongoDB.Driver;
using SoulPilates.Core.DTOs;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;

namespace SoulPilates.Services;

/// <summary>
/// Per-staff-member, per-month KPI configuration for reception and instructor
/// roles. Deliberately separate from <see cref="ReceptionistKpiService"/> —
/// that legacy studio-wide service keeps computing historical months
/// (including December 2026, already in flight for Linh) exactly as before.
/// This service only governs months on or after <see cref="ReceptionEarliestMonth"/>
/// for reception, so there is never a month where two systems both claim to
/// pay a receptionist. Instructor KPI is brand new (nothing to collide with),
/// so it's open from <see cref="InstructorEarliestMonth"/> onward.
/// </summary>
public class StaffKpiService : IStaffKpiService
{
    private static readonly DateTime ReceptionEarliestMonth = new(2027, 1, 1);
    private static readonly DateTime InstructorEarliestMonth = new(2026, 12, 1);

    private readonly IMongoCollection<Staff> _staff;
    private readonly IMongoCollection<StaffKpiConfig> _configs;
    private readonly IMongoCollection<CalendarSession> _sessions;

    public StaffKpiService(MongoDbContext db)
    {
        _staff = db.GetCollection<Staff>("Staff");
        _configs = db.GetCollection<StaffKpiConfig>("StaffKpiConfigs");
        _sessions = db.GetCollection<CalendarSession>("CalendarSessions");

        _configs.Indexes.CreateOne(new CreateIndexModel<StaffKpiConfig>(
            Builders<StaffKpiConfig>.IndexKeys
                .Ascending(x => x.StaffId)
                .Ascending(x => x.Year)
                .Ascending(x => x.Month)));
    }

    private static DateTime EarliestFor(string staffType) =>
        staffType == "INSTRUCTOR" ? InstructorEarliestMonth : ReceptionEarliestMonth;

    private static bool IsEligibleForMonth(Staff staff, int year, int month)
    {
        var key = $"{year:D4}-{month:D2}";
        if (staff.KpiEligibilityByMonth.TryGetValue(key, out var overridden)) return overridden;
        return staff.KpiEligible;
    }

    public async Task<List<StaffKpiEligibilityDto>> ListEligibleStaffAsync(string staffType, int year, int month, CancellationToken ct = default)
    {
        var role = staffType == "INSTRUCTOR" ? "INSTRUCTOR" : "RECEPTIONIST";
        // Instructors may hold any instructor-ish role (HEADINSTRUCTOR included);
        // reception stays exact-match since it's the smaller, simpler pool.
        var filter = staffType == "INSTRUCTOR"
            ? Builders<Staff>.Filter.In(s => s.Role, new[] { "INSTRUCTOR", "HEADINSTRUCTOR" })
            : Builders<Staff>.Filter.Eq(s => s.Role, role);
        filter &= Builders<Staff>.Filter.Eq(s => s.IsActive, true);

        var staffList = await _staff.Find(filter).ToListAsync(ct);
        return staffList
            .Where(s => staffType != "INSTRUCTOR" || IsEligibleForMonth(s, year, month))
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Select(s => new StaffKpiEligibilityDto
            {
                StaffId = s.Id!,
                StaffName = s.Name,
                KpiEligible = s.KpiEligible,
                KpiEligibilityByMonth = s.KpiEligibilityByMonth,
            })
            .ToList();
    }

    public async Task<StaffKpiConfigDto> GetOrCreateConfigAsync(string staffId, string staffType, int year, int month, CancellationToken ct = default)
    {
        var requested = new DateTime(year, month, 1);
        if (requested < EarliestFor(staffType))
            throw new InvalidOperationException(
                $"{staffType} KPI configs start {EarliestFor(staffType):yyyy-MM} — earlier months stay on the legacy system.");

        var staff = await _staff.Find(s => s.Id == staffId).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException($"Staff {staffId} not found.");

        var existing = await _configs.Find(c => c.StaffId == staffId && c.StaffType == staffType && c.Year == year && c.Month == month)
            .FirstOrDefaultAsync(ct);

        if (existing is null)
        {
            // Carry forward the most recent prior month's config for this staff member, if any.
            var prior = await _configs.Find(c => c.StaffId == staffId && c.StaffType == staffType
                    && (c.Year < year || (c.Year == year && c.Month < month)))
                .SortByDescending(c => c.Year).ThenByDescending(c => c.Month)
                .FirstOrDefaultAsync(ct);

            existing = new StaffKpiConfig
            {
                StaffId = staffId,
                StaffType = staffType,
                Year = year,
                Month = month,
                ConfigInitialized = true,
                HeadcountTiers = prior is not null ? CloneTiers(prior.HeadcountTiers) : DefaultHeadcountTiers(),
                CustomKpis = prior is not null ? CloneCustom(prior.CustomKpis) : new List<CustomKpiItem>(),
                MaxKpiAmount = prior?.MaxKpiAmount ?? 2_000_000m,
                Categories = prior is not null ? CloneCategories(prior.Categories) : DefaultInstructorCategories(),
                ClassCountBonusTiers = prior is not null ? CloneTiers(prior.ClassCountBonusTiers) : DefaultClassBonusTiers(),
            };
            // Achieved amounts never carry forward — each month starts unachieved.
            foreach (var c in existing.Categories) foreach (var l in c.Lines) l.AchievedAmount = 0;
            foreach (var t in existing.CustomKpis) t.AchievedAmount = 0;
            existing.HeadcountAchieved = 0;
            existing.ClassesTaughtThisMonth = 0;

            await _configs.InsertOneAsync(existing, cancellationToken: ct);
        }

        return await ToDtoAsync(existing, staff, ct);
    }

    public async Task<StaffKpiConfigDto> UpdateConfigAsync(UpdateStaffKpiConfigRequest request, CancellationToken ct = default)
    {
        var requested = new DateTime(request.Year, request.Month, 1);
        if (requested < EarliestFor(request.StaffType))
            throw new InvalidOperationException(
                $"{request.StaffType} KPI configs start {EarliestFor(request.StaffType):yyyy-MM} — earlier months stay on the legacy system.");

        var staff = await _staff.Find(s => s.Id == request.StaffId).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException($"Staff {request.StaffId} not found.");

        // Ensure the row exists (seeds carry-forward on first touch).
        await GetOrCreateConfigAsync(request.StaffId, request.StaffType, request.Year, request.Month, ct);

        var update = Builders<StaffKpiConfig>.Update.Set(c => c.UpdatedAt, DateTime.UtcNow);
        if (request.Note is not null) update = update.Set(c => c.Note, request.Note);
        if (request.HeadcountTiers is not null) update = update.Set(c => c.HeadcountTiers, request.HeadcountTiers);
        if (request.HeadcountAchieved is not null) update = update.Set(c => c.HeadcountAchieved, request.HeadcountAchieved.Value);
        if (request.CustomKpis is not null) update = update.Set(c => c.CustomKpis, request.CustomKpis);
        if (request.MaxKpiAmount is not null) update = update.Set(c => c.MaxKpiAmount, request.MaxKpiAmount.Value);
        if (request.Categories is not null) update = update.Set(c => c.Categories, request.Categories);
        if (request.ClassCountBonusTiers is not null) update = update.Set(c => c.ClassCountBonusTiers, request.ClassCountBonusTiers);

        await _configs.UpdateOneAsync(
            c => c.StaffId == request.StaffId && c.StaffType == request.StaffType && c.Year == request.Year && c.Month == request.Month,
            update, cancellationToken: ct);

        var saved = await _configs.Find(c => c.StaffId == request.StaffId && c.StaffType == request.StaffType && c.Year == request.Year && c.Month == request.Month)
            .FirstAsync(ct);
        return await ToDtoAsync(saved, staff, ct);
    }

    public async Task UpdateEligibilityAsync(UpdateStaffKpiEligibilityRequest request, CancellationToken ct = default)
    {
        var update = Builders<Staff>.Update.Set(s => s.UpdatedAt, DateTime.UtcNow);
        if (request.KpiEligible is not null) update = update.Set(s => s.KpiEligible, request.KpiEligible.Value);
        if (request.KpiEligibilityByMonth is not null) update = update.Set(s => s.KpiEligibilityByMonth, request.KpiEligibilityByMonth);
        await _staff.UpdateOneAsync(s => s.Id == request.StaffId, update, cancellationToken: ct);
    }

    // ── Helpers ────────────────────────────────────────────────────

    // Classes taught is never admin-entered — it mirrors PayrollService's own
    // instructor session scope exactly (CompletedSessions in the month) so
    // this always matches what payroll/the instructor portal already count.
    private async Task<int> ComputeClassesTaughtAsync(string staffId, int year, int month, CancellationToken ct)
    {
        var start = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddMonths(1).AddTicks(-1);
        return (int)await _sessions.CountDocumentsAsync(
            s => s.InstructorId == staffId
                && s.StartTime >= start && s.StartTime <= end
                && s.Status == "COMPLETED"
                && s.Origin != "BLOCK",
            cancellationToken: ct);
    }

    private async Task<StaffKpiConfigDto> ToDtoAsync(StaffKpiConfig c, Staff staff, CancellationToken ct)
    {
        var classesTaught = c.StaffType == "INSTRUCTOR"
            ? await ComputeClassesTaughtAsync(c.StaffId, c.Year, c.Month, ct)
            : 0;

        var achieved = c.HeadcountAchievedAmount()
            + c.CustomKpis.Sum(x => x.AchievedAmount)
            + c.Categories.Sum(cat => cat.Lines.Sum(l => l.AchievedAmount))
            + c.ClassCountBonusTiers.Where(t => classesTaught >= t.Goal).OrderByDescending(t => t.Goal).Select(t => t.RewardAmount).FirstOrDefault();

        var categoryMaxSum = c.Categories.Sum(cat => cat.MaxAmount);

        return new StaffKpiConfigDto
        {
            Id = c.Id!,
            StaffId = c.StaffId,
            StaffName = staff.Name,
            StaffType = c.StaffType,
            Year = c.Year,
            Month = c.Month,
            Note = c.Note,
            HeadcountTiers = c.HeadcountTiers,
            HeadcountAchieved = c.HeadcountAchieved,
            CustomKpis = c.CustomKpis,
            MaxKpiAmount = c.MaxKpiAmount,
            Categories = c.Categories,
            ClassCountBonusTiers = c.ClassCountBonusTiers,
            ClassesTaughtThisMonth = classesTaught,
            TotalAchievedAmount = achieved,
            CategoryMaxSum = categoryMaxSum,
            CategoriesBalanced = categoryMaxSum == c.MaxKpiAmount,
        };
    }

    private static List<KpiTier> CloneTiers(List<KpiTier> src) =>
        src.Select(t => new KpiTier { Label = t.Label, Goal = t.Goal, RewardAmount = t.RewardAmount }).ToList();

    private static List<CustomKpiItem> CloneCustom(List<CustomKpiItem> src) =>
        src.Select(t => new CustomKpiItem { Label = t.Label, MaxAmount = t.MaxAmount, AchievedAmount = 0 }).ToList();

    private static List<InstructorKpiCategory> CloneCategories(List<InstructorKpiCategory> src) =>
        src.Select(cat => new InstructorKpiCategory
        {
            Name = cat.Name,
            MaxAmount = cat.MaxAmount,
            Lines = cat.Lines.Select(l => new InstructorKpiLine
            {
                Label = l.Label,
                MaxAmount = l.MaxAmount,
                Tiers = CloneTiers(l.Tiers),
                AchievedAmount = 0,
            }).ToList(),
        }).ToList();

    private static List<KpiTier> DefaultHeadcountTiers() => new()
    {
        new KpiTier { Label = "10 clients", Goal = 10, RewardAmount = 100_000m },
        new KpiTier { Label = "20 clients", Goal = 20, RewardAmount = 200_000m },
        new KpiTier { Label = "30 clients", Goal = 30, RewardAmount = 300_000m },
        new KpiTier { Label = "40 clients", Goal = 40, RewardAmount = 400_000m },
        new KpiTier { Label = "50 clients", Goal = 50, RewardAmount = 500_000m },
    };

    private static List<KpiTier> DefaultClassBonusTiers() => new()
    {
        new KpiTier { Label = "80 classes", Goal = 80, RewardAmount = 200_000m },
        new KpiTier { Label = "110 classes", Goal = 110, RewardAmount = 300_000m },
    };

    private static List<InstructorKpiCategory> DefaultInstructorCategories() => new()
    {
        new InstructorKpiCategory
        {
            Name = "Coach Development & Training",
            MaxAmount = 1_000_000m,
            Lines = new()
            {
                new InstructorKpiLine { Label = "Training", MaxAmount = 500_000m },
                new InstructorKpiLine { Label = "Exam", MaxAmount = 500_000m },
            },
        },
        new InstructorKpiCategory
        {
            Name = "Customer Service",
            MaxAmount = 1_000_000m,
            Lines = new()
            {
                new InstructorKpiLine
                {
                    Label = "Google reviews",
                    MaxAmount = 200_000m,
                    Tiers = new()
                    {
                        new KpiTier { Label = "3 reviews", Goal = 3, RewardAmount = 50_000m },
                        new KpiTier { Label = "6 reviews", Goal = 6, RewardAmount = 100_000m },
                    },
                },
            },
        },
        new InstructorKpiCategory
        {
            Name = "Marketing",
            MaxAmount = 500_000m,
            Lines = new()
            {
                new InstructorKpiLine
                {
                    Label = "Videos",
                    MaxAmount = 500_000m,
                    Tiers = new()
                    {
                        new KpiTier { Label = "1 video", Goal = 1, RewardAmount = 50_000m },
                        new KpiTier { Label = "2 videos", Goal = 2, RewardAmount = 100_000m },
                    },
                },
            },
        },
        new InstructorKpiCategory
        {
            Name = "Contact / Customer Care",
            MaxAmount = 300_000m,
            Lines = new()
            {
                new InstructorKpiLine { Label = "Timely messaging", MaxAmount = 300_000m },
            },
        },
    };
}

internal static class StaffKpiConfigExtensions
{
    public static decimal HeadcountAchievedAmount(this StaffKpiConfig c)
    {
        var hit = c.HeadcountTiers.Where(t => c.HeadcountAchieved >= t.Goal).OrderByDescending(t => t.Goal).FirstOrDefault();
        return hit?.RewardAmount ?? 0m;
    }
}
