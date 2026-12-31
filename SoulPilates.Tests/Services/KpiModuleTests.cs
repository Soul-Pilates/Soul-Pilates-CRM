using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services;

public class KpiModuleTests(MongoFixture fixture) : IClassFixture<MongoFixture>
{
    private static string Id() => ObjectId.GenerateNewId().ToString();

    [Fact]
    public async Task Monthly_override_survives_a_change_to_default_eligibility()
    {
        var db = fixture.Context.Database;
        var staff = new FinanceStaff(db);
        var id = Id();
        await db.GetCollection<Staff>("Staff").InsertOneAsync(new Staff
        {
            Id = id, Name = "Instructor", Role = "HEADINSTRUCTOR", IsActive = true
        });
        var service = new StaffKpiService(db, AccountingFixtureServices.Owners(fixture.Context),
            new PayrollSummary(db, new PayrollSchedule(db)), staff, new FinanceInvoices(db),
            new ProductService(db), new ApprovedReviews(db));
        await service.UpdateEligibilityAsync(new()
        {
            StaffId = id, KpiEligibilityByMonth = new() { ["2027-01"] = true }
        });
        await service.UpdateEligibilityAsync(new() { StaffId = id, KpiEligible = false });

        Assert.Contains(await service.ListEligibleStaffAsync("INSTRUCTOR", 2027, 1), x => x.StaffId == id);
        Assert.DoesNotContain(await service.ListEligibleStaffAsync("INSTRUCTOR", 2027, 2), x => x.StaffId == id);
    }

    [Fact]
    public async Task Monthly_counts_exclude_next_month_and_count_each_arriving_client_once()
    {
        var db = fixture.Context.Database;
        var summary = new PayrollSummary(db, new PayrollSchedule(db));
        var instructor = Id();
        var client = Id();
        var january = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (var date in new[] { january, january.AddDays(1), january.AddMonths(1) })
        {
            var session = Id();
            await db.GetCollection<CalendarSession>("CalendarSessions").InsertOneAsync(new CalendarSession
            {
                Id = session, InstructorId = instructor, StartTime = date, Status = "COMPLETED"
            });
            await db.GetCollection<Attendance>("Attendances").InsertOneAsync(new Attendance
            {
                Id = Id(), CalendarSessionId = session, ClientId = date.Month == 1 ? client : Id(),
                Status = date == january ? "CHECKED_IN" : "ARRIVED"
            });
        }

        Assert.Equal(2, await summary.ComputeClassesTaughtAsync(instructor, 2027, 1, default));
        Assert.Equal(1, await summary.ComputeHeadcountAsync(2027, 1, default));
    }
}
