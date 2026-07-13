using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Reporting;

namespace SoulPilates.Migration.Commands;

/// <summary>
/// Seeds <see cref="ClassBlueprint"/> records for all 12 group classes and
/// 1 generic private class template, complete with <see cref="WeeklySlot"/>
/// schedules derived from the Instagram promotional material.
///
/// Idempotent: skips any blueprint whose ClassName already exists.
/// </summary>
internal sealed class BlueprintSeedCommand : IMigrationCommand
{
    private readonly IMongoCollection<ClassBlueprint> _blueprints;
    private readonly IMongoCollection<Staff> _staff;

    public BlueprintSeedCommand(MongoDbContext db)
    {
        _blueprints = db.GetCollection<ClassBlueprint>("ClassBlueprints");
        _staff = db.GetCollection<Staff>("Staff");
    }

    public string Name => "blueprints";

    public string Description => "Seed ClassBlueprints from Instagram schedule (12 group + 1 private).";

    public async Task<MigrationReport> RunAsync(string? csvPath, bool commit, CancellationToken ct)
    {
        var report = new MigrationReport { CommandName = Name, Committed = commit };

        // Resolve default instructor (Nhi is the primary instructor for most classes)
        var nhi = await _staff.Find(x => x.Name == "Nhi").FirstOrDefaultAsync(ct);
        var nhiId = nhi?.Id;
        var nhiName = nhi?.Name ?? "Nhi";

        var blueprints = BuildBlueprints(nhiId, nhiName);

        foreach (var bp in blueprints)
        {
            var exists = await _blueprints.Find(x => x.ClassName == bp.ClassName && x.Format == bp.Format)
                .AnyAsync(ct);
            if (exists)
            {
                report.AddIssue(0, null, MigrationIssueSeverity.Info,
                    $"Blueprint '{bp.ClassName}' ({bp.Format}) already exists; skipped.");
                report.Skipped++;
                continue;
            }

            if (!commit)
            {
                Console.WriteLine($"  [DRY] Would create: {bp.ClassName} ({bp.Format}, {bp.WeeklySlots.Count} slots)");
                report.Created++;
                continue;
            }

            await _blueprints.InsertOneAsync(bp, cancellationToken: ct);
            Console.WriteLine($"  ✓ Created: {bp.ClassName} ({bp.Format}, {bp.DifficultyLevel}, {bp.WeeklySlots.Count} slots)");
            report.Created++;
        }

        report.FinishedAt = DateTime.UtcNow;
        return report;
    }

    private static List<ClassBlueprint> BuildBlueprints(string? nhiId, string nhiName) => new()
    {
        // ═══════════════════════════════════════════════════════════════
        //  LEVEL 1 (BEGINNER) — 6 classes
        // ═══════════════════════════════════════════════════════════════

        new ClassBlueprint
        {
            ClassName = "Core Restore",
            DifficultyLevel = "BEGINNER",
            Format = "GROUP",
            FocusArea = "CORE",
            DurationMinutes = 60,
            DefaultCapacity = 6,
            DropInPrice = 500_000m,
            EquipmentType = "Reformer",
            DefaultInstructorId = nhiId,
            DefaultInstructorName = nhiName,
            Description = "Build a strong foundation with gentle core exercises designed to restore function and stability. Perfect for beginners or recovery work.",
            Benefits = new() { "Improved core stability", "Better posture", "Reduced lower back pain" },
            GoodFor = new() { "Beginners", "Post-rehab", "Desk workers" },
            MuscleAreas = new() { "abs", "obliques", "lower_back", "pelvic_floor" },
            Tags = new() { "Core", "Stability", "Foundation" },
            IsFeatured = true,
            IsActive = true,
            ValidFrom = "2025-11-01",
            WeeklySlots = new()
            {
                new() { DayOfWeek = DayOfWeek.Monday,   TimeOfDay = "09:00" },
                new() { DayOfWeek = DayOfWeek.Thursday,  TimeOfDay = "09:00" },
            },
        },

        new ClassBlueprint
        {
            ClassName = "Happy Neck & Shoulder",
            DifficultyLevel = "BEGINNER",
            Format = "GROUP",
            FocusArea = "UPPER_BODY",
            DurationMinutes = 60,
            DefaultCapacity = 6,
            DropInPrice = 500_000m,
            EquipmentType = "Reformer",
            DefaultInstructorId = nhiId,
            DefaultInstructorName = nhiName,
            Description = "Release tension and restore mobility in the neck and shoulder area through targeted Pilates exercises and stretches.",
            Benefits = new() { "Reduced neck tension", "Better shoulder mobility", "Headache relief" },
            GoodFor = new() { "Office workers", "Stress relief", "Posture correction" },
            MuscleAreas = new() { "neck", "trapezius", "deltoids", "rhomboids" },
            Tags = new() { "Neck", "Shoulders", "Tension Relief" },
            IsActive = true,
            ValidFrom = "2025-11-01",
            WeeklySlots = new()
            {
                new() { DayOfWeek = DayOfWeek.Monday,   TimeOfDay = "17:00" },
                new() { DayOfWeek = DayOfWeek.Thursday,  TimeOfDay = "17:00" },
            },
        },

        new ClassBlueprint
        {
            ClassName = "Lower Back Love",
            DifficultyLevel = "BEGINNER",
            Format = "GROUP",
            FocusArea = "BACK",
            DurationMinutes = 60,
            DefaultCapacity = 6,
            DropInPrice = 500_000m,
            EquipmentType = "Reformer",
            DefaultInstructorId = nhiId,
            DefaultInstructorName = nhiName,
            Description = "Strengthen and mobilize the lower back with carefully selected exercises that promote spinal health and pain relief.",
            Benefits = new() { "Lower back pain relief", "Improved spinal mobility", "Core-back connection" },
            GoodFor = new() { "Back pain sufferers", "Sedentary lifestyles", "Prevention" },
            MuscleAreas = new() { "lower_back", "gluteal", "hamstring" },
            Tags = new() { "Lower Back", "Mobility", "Pain Relief" },
            IsActive = true,
            ValidFrom = "2025-11-01",
            WeeklySlots = new()
            {
                new() { DayOfWeek = DayOfWeek.Tuesday,  TimeOfDay = "09:00" },
                new() { DayOfWeek = DayOfWeek.Friday,    TimeOfDay = "09:00" },
            },
        },

        new ClassBlueprint
        {
            ClassName = "Hip & Knee Harmony",
            DifficultyLevel = "BEGINNER",
            Format = "GROUP",
            FocusArea = "LOWER_BODY",
            DurationMinutes = 60,
            DefaultCapacity = 6,
            DropInPrice = 500_000m,
            EquipmentType = "Reformer",
            DefaultInstructorId = nhiId,
            DefaultInstructorName = nhiName,
            Description = "Improve mobility and stability around the hips and knees through targeted strengthening and flexibility work.",
            Benefits = new() { "Better hip mobility", "Knee stability", "Improved gait" },
            GoodFor = new() { "Joint care", "Active recovery", "Mobility improvement" },
            MuscleAreas = new() { "hip_flexors", "gluteal", "quadriceps", "hamstring" },
            Tags = new() { "Hips", "Knees", "Mobility" },
            IsActive = true,
            ValidFrom = "2025-11-01",
            WeeklySlots = new()
            {
                new() { DayOfWeek = DayOfWeek.Wednesday, TimeOfDay = "09:00" },
                new() { DayOfWeek = DayOfWeek.Saturday,  TimeOfDay = "09:00" },
            },
        },

        new ClassBlueprint
        {
            ClassName = "Upper Back Love",
            DifficultyLevel = "BEGINNER",
            Format = "GROUP",
            FocusArea = "BACK",
            DurationMinutes = 60,
            DefaultCapacity = 6,
            DropInPrice = 500_000m,
            EquipmentType = "Reformer",
            DefaultInstructorId = nhiId,
            DefaultInstructorName = nhiName,
            Description = "Open the chest and strengthen the upper back to combat poor posture and rounded shoulders.",
            Benefits = new() { "Better posture", "Reduced upper back pain", "Chest opening" },
            GoodFor = new() { "Posture correction", "Desk workers", "Upper body awareness" },
            MuscleAreas = new() { "upper_back", "trapezius", "rhomboids", "rear_deltoids" },
            Tags = new() { "Upper Back", "Posture", "Chest Opening" },
            IsActive = true,
            ValidFrom = "2025-11-01",
            WeeklySlots = new()
            {
                new() { DayOfWeek = DayOfWeek.Wednesday, TimeOfDay = "17:00" },
            },
        },

        new ClassBlueprint
        {
            ClassName = "Reboot Arms",
            DifficultyLevel = "BEGINNER",
            Format = "GROUP",
            FocusArea = "UPPER_BODY",
            DurationMinutes = 60,
            DefaultCapacity = 6,
            DropInPrice = 500_000m,
            EquipmentType = "Reformer",
            DefaultInstructorId = nhiId,
            DefaultInstructorName = nhiName,
            Description = "Wake up your arms with Pilates-based exercises that build lean strength and improve arm endurance.",
            Benefits = new() { "Toned arms", "Functional strength", "Upper body endurance" },
            GoodFor = new() { "Arm toning", "Beginners", "All fitness levels" },
            MuscleAreas = new() { "biceps", "triceps", "forearms", "deltoids" },
            Tags = new() { "Arms", "Toning", "Strength" },
            IsActive = true,
            ValidFrom = "2025-11-01",
            WeeklySlots = new()
            {
                new() { DayOfWeek = DayOfWeek.Tuesday,  TimeOfDay = "17:00" },
                new() { DayOfWeek = DayOfWeek.Saturday,  TimeOfDay = "14:00" },
            },
        },

        // ═══════════════════════════════════════════════════════════════
        //  LEVEL 2 (INTERMEDIATE) — 6 classes
        // ═══════════════════════════════════════════════════════════════

        new ClassBlueprint
        {
            ClassName = "Core Balance",
            DifficultyLevel = "INTERMEDIATE",
            Format = "GROUP",
            FocusArea = "CORE",
            DurationMinutes = 60,
            DefaultCapacity = 6,
            DropInPrice = 500_000m,
            EquipmentType = "Reformer",
            DefaultInstructorId = nhiId,
            DefaultInstructorName = nhiName,
            Description = "Challenge your core with dynamic balance exercises that build deep stabilizer strength and coordination.",
            Benefits = new() { "Advanced core strength", "Better balance", "Coordination" },
            GoodFor = new() { "Level 1 graduates", "Athletes", "Core challenge" },
            MuscleAreas = new() { "abs", "obliques", "lower_back", "hip_flexors" },
            Tags = new() { "Core", "Balance", "Advanced" },
            IsFeatured = true,
            IsActive = true,
            ValidFrom = "2025-11-01",
            WeeklySlots = new()
            {
                new() { DayOfWeek = DayOfWeek.Tuesday,  TimeOfDay = "10:15" },
                new() { DayOfWeek = DayOfWeek.Friday,    TimeOfDay = "10:15" },
            },
        },

        new ClassBlueprint
        {
            ClassName = "Sculpt Waist",
            DifficultyLevel = "INTERMEDIATE",
            Format = "GROUP",
            FocusArea = "CORE",
            DurationMinutes = 60,
            DefaultCapacity = 6,
            DropInPrice = 500_000m,
            EquipmentType = "Reformer",
            DefaultInstructorId = nhiId,
            DefaultInstructorName = nhiName,
            Description = "Intense oblique and waist-focused workout to build definition and rotational strength.",
            Benefits = new() { "Waist definition", "Rotational strength", "Core power" },
            GoodFor = new() { "Body sculpting", "Athletes", "Core enthusiasts" },
            MuscleAreas = new() { "obliques", "abs", "lower_back", "hip_flexors" },
            Tags = new() { "Waist", "Sculpt", "Obliques" },
            IsActive = true,
            ValidFrom = "2025-11-01",
            WeeklySlots = new()
            {
                new() { DayOfWeek = DayOfWeek.Monday,   TimeOfDay = "10:15" },
                new() { DayOfWeek = DayOfWeek.Thursday,  TimeOfDay = "10:15" },
            },
        },

        new ClassBlueprint
        {
            ClassName = "Sculpt Arms & Shoulders",
            DifficultyLevel = "INTERMEDIATE",
            Format = "GROUP",
            FocusArea = "UPPER_BODY",
            DurationMinutes = 60,
            DefaultCapacity = 6,
            DropInPrice = 500_000m,
            EquipmentType = "Reformer",
            DefaultInstructorId = nhiId,
            DefaultInstructorName = nhiName,
            Description = "Challenging upper body workout targeting arms and shoulders for definition and functional strength.",
            Benefits = new() { "Upper body definition", "Shoulder stability", "Arm strength" },
            GoodFor = new() { "Upper body focus", "Strength building", "Body sculpting" },
            MuscleAreas = new() { "deltoids", "biceps", "triceps", "trapezius" },
            Tags = new() { "Arms", "Shoulders", "Sculpt" },
            IsActive = true,
            ValidFrom = "2025-11-01",
            WeeklySlots = new()
            {
                new() { DayOfWeek = DayOfWeek.Monday, TimeOfDay = "18:15" },
            },
        },

        new ClassBlueprint
        {
            ClassName = "Sculpt Hips & Legs",
            DifficultyLevel = "INTERMEDIATE",
            Format = "GROUP",
            FocusArea = "LOWER_BODY",
            DurationMinutes = 60,
            DefaultCapacity = 6,
            DropInPrice = 500_000m,
            EquipmentType = "Reformer",
            DefaultInstructorId = nhiId,
            DefaultInstructorName = nhiName,
            Description = "Build lean, strong legs and sculpted hips through targeted Pilates exercises on the reformer.",
            Benefits = new() { "Leg definition", "Hip strength", "Lower body power" },
            GoodFor = new() { "Lower body focus", "Athletes", "Body sculpting" },
            MuscleAreas = new() { "gluteal", "quadriceps", "hamstring", "calves" },
            Tags = new() { "Hips", "Legs", "Sculpt" },
            IsActive = true,
            ValidFrom = "2025-11-01",
            WeeklySlots = new()
            {
                new() { DayOfWeek = DayOfWeek.Wednesday, TimeOfDay = "10:15" },
            },
        },

        new ClassBlueprint
        {
            ClassName = "Flow & Energy",
            DifficultyLevel = "INTERMEDIATE",
            Format = "GROUP",
            FocusArea = "FULL_BODY",
            DurationMinutes = 60,
            DefaultCapacity = 6,
            DropInPrice = 500_000m,
            EquipmentType = "Reformer",
            DefaultInstructorId = nhiId,
            DefaultInstructorName = nhiName,
            Description = "A dynamic, flowing class combining strength and flexibility with energetic transitions for a full-body workout.",
            Benefits = new() { "Full body workout", "Increased energy", "Movement flow" },
            GoodFor = new() { "Fitness enthusiasts", "Energy boost", "Full body conditioning" },
            MuscleAreas = new() { "abs", "gluteal", "deltoids", "quadriceps", "hamstring" },
            Tags = new() { "Flow", "Energy", "Full Body" },
            IsActive = true,
            ValidFrom = "2025-11-01",
            WeeklySlots = new()
            {
                new() { DayOfWeek = DayOfWeek.Wednesday, TimeOfDay = "18:15" },
            },
        },

        new ClassBlueprint
        {
            ClassName = "Sculpt Back",
            DifficultyLevel = "INTERMEDIATE",
            Format = "GROUP",
            FocusArea = "BACK",
            DurationMinutes = 60,
            DefaultCapacity = 6,
            DropInPrice = 500_000m,
            EquipmentType = "Reformer",
            DefaultInstructorId = nhiId,
            DefaultInstructorName = nhiName,
            Description = "Strengthen and define the entire back through challenging Pilates exercises focused on the posterior chain.",
            Benefits = new() { "Back definition", "Posture improvement", "Posterior chain strength" },
            GoodFor = new() { "Back strength", "Posture focus", "Body sculpting" },
            MuscleAreas = new() { "upper_back", "lower_back", "lats", "rhomboids" },
            Tags = new() { "Back", "Sculpt", "Posterior Chain" },
            IsActive = true,
            ValidFrom = "2025-11-01",
            WeeklySlots = new()
            {
                new() { DayOfWeek = DayOfWeek.Saturday, TimeOfDay = "10:15" },
            },
        },

        // ═══════════════════════════════════════════════════════════════
        //  GENERIC PRIVATE CLASS
        // ═══════════════════════════════════════════════════════════════

        new ClassBlueprint
        {
            ClassName = "Private Pilates Session",
            DifficultyLevel = "ALL_LEVELS",
            Format = "PRIVATE",
            FocusArea = "FULL_BODY",
            DurationMinutes = 60,
            DefaultCapacity = 1,
            DropInPrice = 850_000m,
            EquipmentType = "Reformer",
            DefaultInstructorId = nhiId,
            DefaultInstructorName = nhiName,
            Description = "One-on-one private Pilates session tailored to your individual goals and needs.",
            Benefits = new() { "Personalised attention", "Goal-specific training", "Faster progress" },
            GoodFor = new() { "All levels", "Specific goals", "Rehabilitation" },
            MuscleAreas = new() { "abs", "gluteal", "lower_back", "upper_back" },
            Tags = new() { "Private", "Personalised", "1-on-1" },
            IsFeatured = true,
            IsActive = true,
            ValidFrom = "2025-11-01",
            WeeklySlots = new()
            {
                // Mon–Fri: 11:30, 14:00, 15:15
                new() { DayOfWeek = DayOfWeek.Monday,    TimeOfDay = "11:30" },
                new() { DayOfWeek = DayOfWeek.Monday,    TimeOfDay = "14:00" },
                new() { DayOfWeek = DayOfWeek.Monday,    TimeOfDay = "15:15" },
                new() { DayOfWeek = DayOfWeek.Tuesday,   TimeOfDay = "11:30" },
                new() { DayOfWeek = DayOfWeek.Tuesday,   TimeOfDay = "14:00" },
                new() { DayOfWeek = DayOfWeek.Tuesday,   TimeOfDay = "15:15" },
                new() { DayOfWeek = DayOfWeek.Wednesday,  TimeOfDay = "11:30" },
                new() { DayOfWeek = DayOfWeek.Wednesday,  TimeOfDay = "14:00" },
                new() { DayOfWeek = DayOfWeek.Wednesday,  TimeOfDay = "15:15" },
                new() { DayOfWeek = DayOfWeek.Thursday,  TimeOfDay = "11:30" },
                new() { DayOfWeek = DayOfWeek.Thursday,  TimeOfDay = "14:00" },
                new() { DayOfWeek = DayOfWeek.Thursday,  TimeOfDay = "15:15" },
                new() { DayOfWeek = DayOfWeek.Friday,    TimeOfDay = "11:30" },
                new() { DayOfWeek = DayOfWeek.Friday,    TimeOfDay = "14:00" },
                new() { DayOfWeek = DayOfWeek.Friday,    TimeOfDay = "15:15" },
                // Saturday: 11:30, 14:00, 15:15
                new() { DayOfWeek = DayOfWeek.Saturday,  TimeOfDay = "11:30" },
                new() { DayOfWeek = DayOfWeek.Saturday,  TimeOfDay = "14:00" },
                new() { DayOfWeek = DayOfWeek.Saturday,  TimeOfDay = "15:15" },
            },
        },
    };
}
