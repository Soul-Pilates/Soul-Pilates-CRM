using FluentAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Configuration;
using SoulPilates.Core.Entities;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Services;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// Tier-A snapshot-integrity contracts for the new <see cref="StaffRateRevision"/>
/// + <see cref="PayrollRun"/> architecture. The Google-Sheets failure mode that
/// motivated this work was: "rate edited in April silently re-prices January when
/// payroll is re-run". These tests pin that this can no longer happen.
///
/// <para>
/// Four contracts are locked here:
/// </para>
/// <list type="number">
///   <item><b>Snapshot at run time.</b> A PayrollRun records the in-force rate
///   sheet inline on every InstructorPayrollResult, so the row is self-describing
///   even if the live Staff document is later edited.</item>
///   <item><b>Rate edits do NOT retroactively re-price.</b> Editing a Staff rate
///   then re-running an earlier month must yield the same totals as the first run.</item>
///   <item><b>Single PayrollRun per period.</b> Two calls to
///   <c>CalculatePayrollAsync</c> for the same (start,end) produce one persisted
///   row, not two — protects downstream AccountingService from double-counting.</item>
///   <item><b>Non-rate edits don't mint revisions.</b> Renaming a staff member
///   (or changing their photo, bio, contact) does not pollute the rate-history view.</item>
/// </list>
/// </summary>
[Collection("Mongo")]
public class PayrollSnapshotIntegrityTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private StaffService _staffService = null!;
    private StaffRateRevisionService _revisionService = null!;
    private PayrollService _payroll = null!;

    public PayrollSnapshotIntegrityTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"snapshot_integrity_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        _revisionService = new StaffRateRevisionService(_ctx.Database);
        _staffService = AccountingFixtureServices.Staff(_ctx, _revisionService);
        _payroll = AccountingFixtureServices.Payroll(_ctx, _revisionService);
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<Staff> SeedStaffViaServiceAsync(decimal groupFlat = 200_000m, decimal ratePerHead = 50_000m)
    {
        // Use the SERVICE rather than direct InsertOneAsync so the create-time
        // bootstrap revision is minted — that's the behaviour we want to lock.
        var staff = new Staff
        {
            Name = "Nhi",
            Role = "INSTRUCTOR",
            IsActive = true,
            GroupFlatRatePerClass = groupFlat,
            GroupRatePerHead = ratePerHead,
            BaseSalary = 1_000_000m,
            HasTieredPrivateCommission = false,
            FlatPrivateCommissionPct = 0.20m,
        };
        return await _staffService.CreateStaffAsync(staff);
    }

    private async Task SeedCompletedGroupAsync(string instructorId, DateTime when, int bookings)
    {
        var session = new CalendarSession
        {
            Id = ObjectId.GenerateNewId().ToString(),
            InstructorId = instructorId,
            StartTime = when,
            EndTime = when.AddHours(1),
            Status = "COMPLETED",
            Capacity = 6,
            CurrentBookings = bookings,
            ClassName = "Mat Flow",
            Format = "GROUP",
            ClassBlueprintId = ObjectId.GenerateNewId().ToString(),
        };
        await _ctx.GetCollection<CalendarSession>("CalendarSessions").InsertOneAsync(session);
    }

    [Fact]
    public async Task Create_staff_mints_initial_bootstrap_revision()
    {
        var staff = await SeedStaffViaServiceAsync();

        var revisions = await _revisionService.ListAsync(staff.Id!);
        revisions.Should().HaveCount(1);
        revisions[0].GroupFlatRatePerClass.Should().Be(200_000m);
        revisions[0].StaffNameSnapshot.Should().Be("Nhi");
    }

    [Fact]
    public async Task Non_rate_edit_does_NOT_mint_a_new_revision()
    {
        // Updating contact-only fields must keep the rate history clean —
        // otherwise the admin's rate-history view becomes meaningless.
        var staff = await SeedStaffViaServiceAsync();
        staff.Phone = "+84 901 000 000";
        staff.Bio = "Updated bio.";
        await _staffService.UpdateStaffAsync(staff.Id!, staff);

        var revisions = await _revisionService.ListAsync(staff.Id!);
        revisions.Should().HaveCount(1, "non-rate edits must not pollute the rate history");
    }

    [Fact]
    public async Task Rate_edit_appends_a_new_revision()
    {
        var staff = await SeedStaffViaServiceAsync();
        staff.GroupFlatRatePerClass = 300_000m; // rate change
        await _staffService.UpdateStaffAsync(staff.Id!, staff);

        var revisions = await _revisionService.ListAsync(staff.Id!);
        revisions.Should().HaveCount(2);
        revisions[1].GroupFlatRatePerClass.Should().Be(300_000m);
    }

    [Fact]
    public async Task Payroll_run_after_rate_edit_does_NOT_reprice_historical_month()
    {
        // The headline contract — this is the Google-Sheets failure mode that
        // motivated the entire snapshot architecture. Run January payroll on the
        // 200k rate, change the rate to 300k in April, then re-run January.
        // January MUST stay on 200k.
        var staff = await SeedStaffViaServiceAsync(groupFlat: 200_000m, ratePerHead: 50_000m);

        // 3 group sessions in January, 3 attendees each.
        //   3 × (200k + 3 × 50k) + base 1m = 3 × 350k + 1m = 2_050_000
        var jan = new DateTime(2026, 1, 15, 9, 0, 0, DateTimeKind.Utc);
        await SeedCompletedGroupAsync(staff.Id!, jan, 3);
        await SeedCompletedGroupAsync(staff.Id!, jan.AddDays(1), 3);
        await SeedCompletedGroupAsync(staff.Id!, jan.AddDays(2), 3);

        var janStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var janEnd = new DateTime(2026, 1, 31, 23, 59, 59, DateTimeKind.Utc);

        var firstRun = await _payroll.CalculatePayrollAsync(janStart, janEnd);
        firstRun.TotalPayroll.Should().Be(2_050_000m);

        // Now hike the rate in April (effectively-from-now revision).
        staff.GroupFlatRatePerClass = 300_000m;
        staff.GroupRatePerHead = 80_000m;
        await _staffService.UpdateStaffAsync(staff.Id!, staff);

        // Re-run January — the same calculation must reproduce 2_050_000.
        var rerun = await _payroll.CalculatePayrollAsync(janStart, janEnd);
        rerun.TotalPayroll.Should().Be(2_050_000m,
            "the in-force-as-of-January rates must be reused on re-run, not the new April rates");

        // Snapshot is visible on the persisted row too.
        rerun.Results.Should().HaveCount(1);
        rerun.Results[0].GroupFlatRatePerClassSnapshot.Should().Be(200_000m);
        rerun.Results[0].GroupRatePerHeadSnapshot.Should().Be(50_000m);
        rerun.Results[0].InstructorNameSnapshot.Should().Be("Nhi");
    }

    [Fact]
    public async Task Calculate_payroll_is_idempotent_per_period()
    {
        // The double-count-protection contract — pre-Tier-A, two consecutive
        // CalculatePayrollAsync calls inserted two PayrollRun rows; the washout
        // would then SUM their TotalPayroll values, doubling labour cost.
        var staff = await SeedStaffViaServiceAsync();
        await SeedCompletedGroupAsync(staff.Id!, new DateTime(2026, 2, 10, 9, 0, 0, DateTimeKind.Utc), 4);

        var start = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 2, 28, 23, 59, 59, DateTimeKind.Utc);

        await _payroll.CalculatePayrollAsync(start, end);
        await _payroll.CalculatePayrollAsync(start, end);
        await _payroll.CalculatePayrollAsync(start, end);

        var runs = await _ctx.GetCollection<PayrollRun>("PayrollRuns")
            .Find(p => p.PeriodStart == start && p.PeriodEnd == end)
            .ToListAsync();
        runs.Should().HaveCount(1, "three identical calls must coalesce into a single persisted row");
    }

    [Fact]
    public async Task Lazy_bootstrap_handles_legacy_staff_inserted_directly()
    {
        // Legacy data path: an old Staff row inserted directly into the DB
        // before the revision system existed. The service must NOT crash —
        // it must lazily synthesise a bootstrap revision and continue.
        var legacy = new Staff
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = "Legacy",
            Role = "INSTRUCTOR",
            IsActive = true,
            GroupFlatRatePerClass = 150_000m,
            CreatedAt = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        await _ctx.GetCollection<Staff>("Staff").InsertOneAsync(legacy);

        var revision = await _revisionService.ResolveAsOfAsync(legacy.Id!, new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc));

        revision.Should().NotBeNull();
        revision!.IsBootstrap.Should().BeTrue();
        revision.GroupFlatRatePerClass.Should().Be(150_000m);
    }
}
