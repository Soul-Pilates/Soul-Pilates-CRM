using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Migration.Abstractions;
using SoulPilates.Migration.Reporting;
using SoulPilates.Services;

namespace SoulPilates.Migration.Commands;

/// <summary>
/// Seeds the <see cref="Staff"/> collection with the studio's known employees
/// and their commission structures. Also creates <see cref="OwnerProfile"/>
/// records for Santino (49%) and Tuan (51%), a <see cref="GlobalSettings"/>
/// document, and the historical <see cref="MonthlyAllocationOverride"/>
/// rows for the Nov 2025–May 2026 cutover period.
///
/// Idempotent: skips any Staff row whose name already exists.
/// </summary>
internal sealed class StaffSeedCommand : IMigrationCommand
{
    private readonly IMongoCollection<Staff> _staff;
    private readonly IMongoCollection<OwnerProfile> _owners;
    private readonly IMongoCollection<GlobalSettings> _settings;
    private readonly IMongoCollection<MonthlyAllocationOverride> _overrides;
    private readonly IMongoCollection<CapitalInvestment> _capital;
    private readonly IMongoCollection<User> _users;

    public StaffSeedCommand(MongoDbContext db)
    {
        _staff = db.GetCollection<Staff>("Staff");
        _owners = db.GetCollection<OwnerProfile>("OwnerProfiles");
        _settings = db.GetCollection<GlobalSettings>("GlobalSettings");
        _overrides = db.GetCollection<MonthlyAllocationOverride>("MonthlyAllocationOverrides");
        _capital = db.GetCollection<CapitalInvestment>("CapitalInvestments");
        _users = db.GetCollection<User>("Users");
    }

    public string Name => "staff-seed";

    public string Description => "Seed Staff, OwnerProfiles, GlobalSettings, allocation overrides, and capital investments.";

    public async Task<MigrationReport> RunAsync(string? csvPath, bool commit, CancellationToken ct)
    {
        var report = new MigrationReport { CommandName = Name, Committed = commit };
        int created = 0;

        // ────────────────────────────────────────────────────────────
        // 1) Staff Records
        // ────────────────────────────────────────────────────────────
        var staffDefs = BuildStaffDefinitions();

        foreach (var s in staffDefs)
        {
            var exists = await _staff.Find(x => x.Name == s.Name).AnyAsync(ct);
            if (exists)
            {
                report.AddIssue(0, null, MigrationIssueSeverity.Info, $"Staff '{s.Name}' already exists; skipped.");
                report.Skipped++;
                continue;
            }

            if (!commit)
            {
                Console.WriteLine($"  [DRY] Would create Staff: {s.Name} ({s.Role})");
                report.Created++;
                continue;
            }

            await _staff.InsertOneAsync(s, cancellationToken: ct);
            Console.WriteLine($"  ✓ Created Staff: {s.Name} ({s.Role}, {s.CommissionModel})");
            created++;
            report.Created++;
        }

        // ────────────────────────────────────────────────────────────
        // 2) Owner Profiles (49/51 split)
        // ────────────────────────────────────────────────────────────
        if (commit)
        {
            var santino = await _staff.Find(x => x.Name == "Santino").FirstOrDefaultAsync(ct);
            var tuan = await _staff.Find(x => x.Name == "Tuan").FirstOrDefaultAsync(ct);

            if (santino != null)
            {
                var exists = await _owners.Find(x => x.StaffId == santino.Id).AnyAsync(ct);
                if (!exists)
                {
                    await _owners.InsertOneAsync(new OwnerProfile
                    {
                        StaffId = santino.Id!,
                        EquitySharePercentage = 49m,
                        IsActiveOwner = true,
                        ReceivesStripePayouts = false,
                        Note = "Co-founder, manages operations & tech",
                    }, cancellationToken: ct);
                    Console.WriteLine("  ✓ Created OwnerProfile: Santino (49%)");
                    report.Created++;
                }
                else
                {
                    Console.WriteLine("  ⤳ OwnerProfile Santino already exists; skipped.");
                    report.Skipped++;
                }
            }
            if (tuan != null)
            {
                var exists = await _owners.Find(x => x.StaffId == tuan.Id).AnyAsync(ct);
                if (!exists)
                {
                    await _owners.InsertOneAsync(new OwnerProfile
                    {
                        StaffId = tuan.Id!,
                        EquitySharePercentage = 51m,
                        IsActiveOwner = true,
                        ReceivesStripePayouts = false,
                        Note = "Co-founder, manages studio & client relations",
                    }, cancellationToken: ct);
                    Console.WriteLine("  ✓ Created OwnerProfile: Tuan (51%)");
                    report.Created++;
                }
                else
                {
                    Console.WriteLine("  ⤳ OwnerProfile Tuan already exists; skipped.");
                    report.Skipped++;
                }
            }
        }
        else
        {
            Console.WriteLine("  [DRY] Would create OwnerProfile: Santino (49%)");
            Console.WriteLine("  [DRY] Would create OwnerProfile: Tuan (51%)");
            report.Created += 2;
        }

        // ────────────────────────────────────────────────────────────
        // 3) GlobalSettings (singleton)
        // ────────────────────────────────────────────────────────────
        if (commit)
        {
            var settingsExists = await _settings.Find(_ => true).AnyAsync(ct);
            if (!settingsExists)
            {
                var gs = new GlobalSettings
                {
                    MarketingSplitPercentage = 5m,
                    SavingsSplitPercentage = 10m,
                    OwnersSplitPercentage = 85m,
                    CancelWindowHoursGroup = 12,
                    CancelWindowHoursPrivate = 24,
                    StripeRoutingMode = StripeRoutingModes.CompanyAccount,
                    AllowOnlinePayment = false,   // Studio only accepts pay-at-studio for now
                    AllowPartialPayment = false,
                    AllowPayAtStudio = true,
                    ExpenseCategories = GlobalSettings.DefaultExpenseCategories.ToList(),
                };
                await _settings.InsertOneAsync(gs, cancellationToken: ct);
                Console.WriteLine("  ✓ Created GlobalSettings (5/10/85 default allocation)");
                report.Created++;
            }
            else
            {
                Console.WriteLine("  ⤳ GlobalSettings already exists; skipped.");
                report.Skipped++;
            }
        }
        else
        {
            Console.WriteLine("  [DRY] Would create GlobalSettings (5/10/85)");
            report.Created++;
        }

        // ────────────────────────────────────────────────────────────
        // 4) Monthly Allocation Overrides (Feb–May 2026: 8/22/70)
        // ────────────────────────────────────────────────────────────
        // Nov 2025–Jan 2026: use global defaults (5/10/85)
        // Feb 2026–May 2026: override to 8/22/70
        var overrideMonths = new (int Year, int Month)[]
        {
            (2026, 2), (2026, 3), (2026, 4), (2026, 5),
        };

        foreach (var (year, month) in overrideMonths)
        {
            if (commit)
            {
                var exists = await _overrides.Find(x => x.Year == year && x.Month == month).AnyAsync(ct);
                if (!exists)
                {
                    await _overrides.InsertOneAsync(new MonthlyAllocationOverride
                    {
                        Year = year,
                        Month = month,
                        MarketingPercentage = 8m,
                        SavingsPercentage = 22m,
                        OwnersPercentage = 70m,
                        Note = "Adjusted allocation from Feb 2026 per P&L sheet",
                    }, cancellationToken: ct);
                    Console.WriteLine($"  ✓ Created AllocationOverride: {year}-{month:D2} (8/22/70)");
                    report.Created++;
                }
                else
                {
                    report.Skipped++;
                }
            }
            else
            {
                Console.WriteLine($"  [DRY] Would create AllocationOverride: {year}-{month:D2} (8/22/70)");
                report.Created++;
            }
        }

        // ────────────────────────────────────────────────────────────
        // 5) Admin User (required by expense/income/merch importers)
        // ────────────────────────────────────────────────────────────
        const string adminEmail = "admin@soulpilates.com.vn";
        if (commit)
        {
            var adminExists = await _users.Find(u => u.Email == adminEmail).AnyAsync(ct);
            if (!adminExists)
            {
                await _users.InsertOneAsync(new User
                {
                    Name = "Soul Pilates Admin",
                    Email = adminEmail,
                    PasswordHash = PasswordHasher.Hash("password"),
                    Role = "Admin",
                }, cancellationToken: ct);
                Console.WriteLine($"  ✓ Created Admin User: {adminEmail}");
                report.Created++;
            }
            else
            {
                Console.WriteLine("  ⤳ Admin user already exists; skipped.");
                report.Skipped++;
            }
        }
        else
        {
            Console.WriteLine($"  [DRY] Would create Admin User: {adminEmail}");
            report.Created++;
        }

        report.FinishedAt = DateTime.UtcNow;
        return report;
    }

    /// <summary>
    /// Builds the 6 staff definitions based on Commission Settings sheet and P&L data.
    /// </summary>
    private static List<Staff> BuildStaffDefinitions() => new()
    {
        // ── Nhi: Lead Instructor ──
        new Staff
        {
            Name = "Nhi",
            Role = "INSTRUCTOR",
            CommissionModel = "PERCENTAGE_TIERED",
            HasTieredPrivateCommission = true,
            Tiers = new List<CommissionTier>
            {
                new() { MinClasses = 0,   MaxClasses = 70,  CommissionPercentage = 0.20m },
                new() { MinClasses = 71,  MaxClasses = 120, CommissionPercentage = 0.25m },
                new() { MinClasses = 121, MaxClasses = 160, CommissionPercentage = 0.30m },
                new() { MinClasses = 161, MaxClasses = null, CommissionPercentage = 0.35m },
            },
            GroupFlatRatePerClass = 40_000m,
            FreeGroupClassRate = 40_000m,
            FreePrivateClassRate = 80_000m,
            BaseSalary = 5_000_000m,
            IsActive = true,
            Bio = "Lead Pilates instructor at Soul Pilates Studio",
            Specialties = new List<string> { "Reformer", "Posture", "Rehabilitation" },
        },

        // ── Linna: Headcount-based Instructor ──
        new Staff
        {
            Name = "Linna",
            Role = "INSTRUCTOR",
            CommissionModel = "FIXED_HEADCOUNT",
            HasTieredPrivateCommission = false,
            HeadcountTiers = new List<HeadcountPayoutTier>
            {
                new() { MinStudents = 1, MaxStudents = 1, RatePerStudent = 175_000m },
                new() { MinStudents = 2, MaxStudents = 2, RatePerStudent = 200_000m },
                new() { MinStudents = 3, MaxStudents = null, RatePerStudent = 250_000m },
            },
            UseMarginalHeadcountTiers = false, // flat (whole-class) — not marginal
            BaseSalary = 0m,
            IsActive = true,
            Bio = "Pilates instructor specialising in group reformer sessions",
            Specialties = new List<string> { "Reformer", "Group Classes" },
        },

        // ── Nhi-new: New instructor (flat 25% private commission) ──
        new Staff
        {
            Name = "Nhi-new",
            Role = "INSTRUCTOR",
            CommissionModel = "PERCENTAGE_TIERED",
            HasTieredPrivateCommission = false,
            FlatPrivateCommissionPct = 0.25m,
            Tiers = new List<CommissionTier>
            {
                new() { MinClasses = 0, MaxClasses = null, CommissionPercentage = 0.25m },
            },
            GroupFlatRatePerClass = 40_000m,
            FreeGroupClassRate = 40_000m,
            FreePrivateClassRate = 80_000m,
            BaseSalary = 5_000_000m,
            IsActive = true,
            Bio = "Pilates instructor",
            Specialties = new List<string> { "Reformer" },
        },

        // ── Phong: Receptionist (Dec–Jan salary only) ──
        new Staff
        {
            Name = "Phong",
            Role = "RECEPTIONIST",
            CommissionModel = "FIXED_SALARY",
            BaseSalary = 2_000_000m,
            IsActive = false, // No longer on payroll after Jan 2026
        },

        // ── Santino: Owner ──
        new Staff
        {
            Name = "Santino",
            Role = "OWNER",
            CommissionModel = "FIXED_SALARY",
            BaseSalary = 5_000_000m,
            IsActive = true,
        },

        // ── Tuan: Owner ──
        new Staff
        {
            Name = "Tuan",
            Role = "OWNER",
            CommissionModel = "FIXED_SALARY",
            BaseSalary = 0m,
            IsActive = true,
        },
    };
}
