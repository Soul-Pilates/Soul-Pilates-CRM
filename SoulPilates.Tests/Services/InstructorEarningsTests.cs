using SoulPilates.Persistence.MongoDB;
using FluentAssertions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P3-S10 — instructor self-service earnings endpoint.
///
/// Four contract-locking cases:
///  1. Live current-month aggregation matches what the admin payroll
///     path would produce for the same instructor in the same window.
///  2. Per-instructor recalc DOES NOT persist a PayrollRun row —
///     prevents the portal from polluting admin audit history.
///  3. Tier-progress reports correct classes-to-next-tier for an
///     instructor in the middle of a ladder.
///  4. Tier-progress reports null ClassesToNextTier when above the top
///     rung — the frontend uses this to hide the "X more to next" hint.
/// </summary>
[Collection("Mongo")]
public class InstructorEarningsTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _fixture;
    private MongoDbContext _ctx = null!;
    private InstructorService _service = null!;
    private PayrollService _payroll = null!;

    public InstructorEarningsTests(MongoFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        var dbName = $"instructorearn_tests_{Guid.NewGuid():N}";
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = _fixture.ConnectionString,
            DatabaseName = dbName,
        });
        _ctx = new MongoDbContext(options);
        var revisions = new StaffRateRevisionService(_ctx.Database);
        _payroll = AccountingFixtureServices.Payroll(_ctx, revisions);
        _service = new InstructorService(new SalaryExpenses(_ctx.Database), _payroll, new StaffDirectory(_ctx.Database), new InstructorSchedule(_ctx.Database));
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>
    /// Seed a Staff row with the given tier ladder. Default ladder:
    /// [0,10) flat 15%, [10,30] 20%, [31,∞] 30%.
    /// </summary>
    private async Task<Staff> SeedStaffAsync(
        string name = "Alice",
        List<CommissionTier>? tiers = null,
        decimal flatPct = 0.15m,
        bool hasTiered = true)
    {
        tiers ??= new List<CommissionTier>
        {
            new() { MinClasses = 10, MaxClasses = 30, CommissionPercentage = 0.20m },
            new() { MinClasses = 31, MaxClasses = null, CommissionPercentage = 0.30m },
        };

        var staff = new Staff
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Name = name,
            Role = "INSTRUCTOR",
            IsActive = true,
            Tiers = tiers,
            HasTieredPrivateCommission = hasTiered,
            FlatPrivateCommissionPct = flatPct,
            GroupFlatRatePerClass = 200_000m,
            GroupRatePerHead = 50_000m,
            BaseSalary = 1_000_000m,
        };
        await _ctx.GetCollection<Staff>("Staff").InsertOneAsync(staff);
        return staff;
    }

    private async Task SeedCompletedGroupSessionAsync(string instructorId, DateTime when, int bookings)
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
        await _ctx.SeedHeldClassAsync(session);
    }

    [Fact]
    public async Task GetCurrentMonthEarnings_matches_payroll_service_for_same_window()
    {
        // Seed two completed group sessions inside the current month.
        // Hybrid rate: flat class fee, headcount and 15% of collected revenue.
        const decimal expectedGroup = 2 * (200_000m + 3 * 50_000m + 3 * 200_000m * 0.15m);
        var alice = await SeedStaffAsync();
        var now = DateTime.UtcNow;
        var midMonth = new DateTime(now.Year, now.Month, 5, 10, 0, 0, DateTimeKind.Utc);
        await _ctx.GetCollection<Expense>("Expenses").InsertOneAsync(new Expense
        {
            DateIncurred = midMonth, SalaryForStaffId = alice.Id, Amount = 1_000_000m, Category = "Salaries"
        });
        await SeedCompletedGroupSessionAsync(alice.Id!, midMonth, bookings: 3);
        await SeedCompletedGroupSessionAsync(alice.Id!, midMonth.AddDays(1), bookings: 3);

        var earnings = await _service.GetCurrentMonthEarningsAsync(alice.Id);

        earnings.Should().NotBeNull();
        earnings!.TotalGroupClasses.Should().Be(2);
        earnings.GroupClassEarnings.Should().Be(expectedGroup);
        earnings.BaseSalaryAmount.Should().Be(1_000_000m);
        earnings.TotalPay.Should().Be(1_000_000m + expectedGroup);
        earnings.TotalPrivateClasses.Should().Be(0);
    }

    [Fact]
    public async Task GetCurrentMonthEarnings_does_not_persist_a_payroll_run()
    {
        // The contract-locker. The instructor portal is hit on every
        // dashboard refresh; if any of those refreshes were to mint a
        // PayrollRun row, the admin's monthly payroll history would
        // be drowned in noise. Guard against future "helpful"
        // refactors that re-introduce persistence.
        var alice = await SeedStaffAsync();
        var now = DateTime.UtcNow;
        await SeedCompletedGroupSessionAsync(alice.Id!, new DateTime(now.Year, now.Month, 3, 9, 0, 0, DateTimeKind.Utc), bookings: 4);

        // Two consecutive calls — simulates an instructor refreshing
        // the page once, then again. Neither call may write to the
        // PayrollRuns collection.
        await _service.GetCurrentMonthEarningsAsync(alice.Id);
        await _service.GetCurrentMonthEarningsAsync(alice.Id);

        var runCount = await _ctx.GetCollection<PayrollRun>("PayrollRuns").CountDocumentsAsync(FilterDefinition<PayrollRun>.Empty);
        runCount.Should().Be(0, "the instructor portal must not pollute the admin payroll audit history");
    }

    [Fact]
    public async Task TierProgress_reports_classes_to_next_tier_when_mid_ladder()
    {
        // The Staff seed default ladder is:
        //   flat 15% under 10 classes
        //   tier [10,30] → 20%
        //   tier [31,∞)  → 30%
        // Position the instructor at 12 private classes — they're inside
        // the 20% rung, with 19 more to reach the 30% tier (rung min 31).
        var alice = await SeedStaffAsync();

        // Seed 12 completed private sessions with paid attendees.
        var now = DateTime.UtcNow;
        for (var i = 0; i < 12; i++)
        {
            var session = new CalendarSession
            {
                Id = ObjectId.GenerateNewId().ToString(),
                InstructorId = alice.Id!,
                StartTime = new DateTime(now.Year, now.Month, Math.Min(28, i + 1), 9, 0, 0, DateTimeKind.Utc),
                EndTime = new DateTime(now.Year, now.Month, Math.Min(28, i + 1), 10, 0, 0, DateTimeKind.Utc),
                Status = "COMPLETED",
                Capacity = 1,         // → private
                CurrentBookings = 1,
                ClassName = "Reformer",
                Format = "PRIVATE",
                ClassBlueprintId = ObjectId.GenerateNewId().ToString(),
            };
            await _ctx.SeedHeldClassAsync(session);
        }

        var earnings = await _service.GetCurrentMonthEarningsAsync(alice.Id);

        earnings.Should().NotBeNull();
        earnings!.TotalPrivateClasses.Should().Be(12);
        earnings.TierProgress.Should().NotBeNull();
        earnings.TierProgress!.CurrentRate.Should().Be(0.20m);
        earnings.TierProgress.ClassesAtCurrentTier.Should().Be(12);
        earnings.TierProgress.ClassesToNextTier.Should().Be(19); // 31 - 12
        earnings.TierProgress.NextTierRate.Should().Be(0.30m);
    }

    [Fact]
    public async Task TierProgress_reports_null_classes_to_next_when_above_top_rung()
    {
        // Same default ladder; position the instructor at 50 private
        // classes — comfortably above the top rung (which starts at 31).
        // Expectation: ClassesToNextTier and NextTierRate both null,
        // so the frontend hides the "X more to next tier" hint.
        var alice = await SeedStaffAsync();
        var now = DateTime.UtcNow;
        for (var i = 0; i < 50; i++)
        {
            // Spread sessions across the month — day 1..28, then wrap
            // back into the first week's slots (different hours so we
            // don't collide on a unique-time constraint, though Mongo
            // doesn't have one here).
            var dayOfMonth = (i % 28) + 1;
            var hour = 6 + (i / 28); // 6 or 7
            var session = new CalendarSession
            {
                Id = ObjectId.GenerateNewId().ToString(),
                InstructorId = alice.Id!,
                StartTime = new DateTime(now.Year, now.Month, dayOfMonth, hour, 0, 0, DateTimeKind.Utc),
                EndTime = new DateTime(now.Year, now.Month, dayOfMonth, hour + 1, 0, 0, DateTimeKind.Utc),
                Status = "COMPLETED",
                Capacity = 1,
                CurrentBookings = 1,
                ClassName = "Reformer",
                Format = "PRIVATE",
                ClassBlueprintId = ObjectId.GenerateNewId().ToString(),
            };
            await _ctx.SeedHeldClassAsync(session);
        }

        var earnings = await _service.GetCurrentMonthEarningsAsync(alice.Id);

        earnings.Should().NotBeNull();
        earnings!.TotalPrivateClasses.Should().Be(50);
        earnings.TierProgress.Should().NotBeNull();
        earnings.TierProgress!.CurrentRate.Should().Be(0.30m);
        earnings.TierProgress.ClassesToNextTier.Should().BeNull("instructor is already on the top rung");
        earnings.TierProgress.NextTierRate.Should().BeNull("there is no next rung to bump into");
    }

    [Fact]
    public async Task Group_promo_is_already_reflected_in_the_amount_collected()
    {
        var staff = await SeedStaffAsync();
        var start = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        var session = new CalendarSession
        {
            ClassBlueprintId = ObjectId.GenerateNewId().ToString(), InstructorId = staff.Id!,
            StartTime = start, EndTime = start.AddHours(1), Format = "GROUP",
            Capacity = 6, Status = "COMPLETED", DropInPrice = 200_000m
        };
        await _ctx.GetCollection<CalendarSession>("CalendarSessions").InsertOneAsync(session);
        await _ctx.GetCollection<Attendance>("Attendances").InsertOneAsync(new Attendance
        {
            ClientId = ObjectId.GenerateNewId().ToString(), CalendarSessionId = session.Id,
            Status = "ARRIVED", Quantity = 2, PaymentMethod = "PAY_AT_STUDIO",
            AmountPaid = 200_000m, PromoDiscountAmount = 200_000m
        });

        var result = await _payroll.CalculateForInstructorAsync(staff.Id!, start, start.AddMonths(1));
        result!.GroupClassEarnings.Should().Be(200_000m + 50_000m + 200_000m * 0.15m);
    }

    /// <summary>
    /// Business rule contract test — the exact scenario from the product spec:
    ///   Base class price (from blueprint DropInPrice): 500,000 VND
    ///   Partner referral discount: 10%  →  deducted amount: 50,000 VND
    ///   Net price after discount:           450,000 VND
    ///   Instructor commission rate: 25%
    ///   Expected instructor payout:  25% × 450,000 = 112,500 VND
    ///
    /// The key invariant is that the commission percentage is applied AFTER the
    /// referral discount is subtracted from the blueprint price, not before.
    /// </summary>
    [Theory]
    [InlineData("PAY_AT_STUDIO", 0)]
    [InlineData("PAY_AT_STUDIO", 500_000)]
    [InlineData("PAY_AT_STUDIO", 450_000)] // Legacy POS recorded a net unit price.
    [InlineData("PACKAGE_CREDIT", 0)]
    public async Task PrivateClass_WithReferralDiscount_ComputesCommissionOnNetPrice(string method, int invoiceUnitPrice)
    {
        // Arrange — instructor on a flat 25% private commission rate (no tiers).
        var alice = await SeedStaffAsync(
            name: "Alice",
            tiers: new List<CommissionTier>(),   // no tiers → use flat rate
            flatPct: 0.25m,
            hasTiered: false);

        var now = DateTime.UtcNow;
        var sessionDate = new DateTime(now.Year, now.Month, 10, 9, 0, 0, DateTimeKind.Utc);

        // Seed a completed private session with the blueprint drop-in price = 500,000₫.
        var session = new CalendarSession
        {
            Id = ObjectId.GenerateNewId().ToString(),
            InstructorId = alice.Id!,
            StartTime = sessionDate,
            EndTime = sessionDate.AddHours(1),
            Status = "COMPLETED",
            Capacity = 1,       // private
            CurrentBookings = 1,
            ClassName = "Reformer Private",
            Format = "PRIVATE",
            ClassBlueprintId = ObjectId.GenerateNewId().ToString(),
            DropInPrice = 500_000m,   // blueprint price snapshot
        };
        await _ctx.GetCollection<CalendarSession>("CalendarSessions").InsertOneAsync(session);

        // Cash is already net. A credit with no package value uses the gross drop-in price.
        var attendance = new Attendance
        {
            Id = ObjectId.GenerateNewId().ToString(),
            CalendarSessionId = session.Id,
            ClientId = ObjectId.GenerateNewId().ToString(),
            Status = "CHECKED_IN",
            BookedAt = sessionDate,
            BookingSource = "WALK_IN",
            PaymentMethod = method,
            PackageInstanceId = null,
            AmountPaid = method == "PAY_AT_STUDIO" ? 450_000m : 0m,
            AmountDueAtStudio = 0m,
            ReferralDiscountPct = 0.10m,        // 10% partner referral discount
            Quantity = 1,
        };
        await _ctx.GetCollection<Attendance>("Attendances").InsertOneAsync(attendance);

        if (invoiceUnitPrice > 0)
        {
            await _ctx.SeedInvoiceAsync(new Invoice
            {
                InvoiceNumber = "REF-01", ClientId = attendance.ClientId, Status = "PAID",
                TotalGross = invoiceUnitPrice, TotalDiscount = invoiceUnitPrice - 450_000m, TotalNet = 450_000m,
                Lines = [new InvoiceLine
                {
                    AttendanceId = attendance.Id, Quantity = 1, UnitPrice = invoiceUnitPrice,
                    LineDiscount = 50_000m, LineTotal = invoiceUnitPrice - 50_000m
                }]
            });
        }

        // Act
        var earnings = await _payroll.CalculateForInstructorAsync(
            alice.Id!,
            new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1).AddTicks(-1));

        // Assert
        earnings.Should().NotBeNull();
        earnings!.TotalPrivateClasses.Should().Be(1);

        // The referral deduction must happen BEFORE the commission multiplication:
        //   net price = 500,000 × (1 − 0.10) = 450,000
        //   commission = 450,000 × 0.25       = 112,500
        const decimal expectedCommission = 112_500m;
        earnings.PrivateClassEarnings.Should().Be(expectedCommission,
            because: "commission must be 25% of the net-of-referral price (450,000₫), not the gross price (500,000₫)");

        // Total = base salary + 0 group + 112,500 private
        earnings.TotalPay.Should().Be(alice.BaseSalary + expectedCommission);
    }
}
