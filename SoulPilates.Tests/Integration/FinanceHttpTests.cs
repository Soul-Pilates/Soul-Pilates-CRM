using System.Net;
using System.Net.Http.Json;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Entities;

namespace SoulPilates.Tests.Integration;

[Collection("API host")]
public sealed class FinanceHttpTests(PeopleHttpFixture fixture) : IClassFixture<PeopleHttpFixture>
{
    private static string Id() => ObjectId.GenerateNewId().ToString();
    private IMongoCollection<T> Rows<T>(string name) => fixture.Db.GetCollection<T>(name);

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    [Fact]
    public async Task PayrollUsesPaidInvoicesWhileWashoutUsesCollectionsNetOfFees()
    {
        using var client = fixture.Client("Accountant");
        var start = new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        await Rows<Staff>("Staff").InsertOneAsync(new Staff
        {
            Id = Id(), Name = "Mai", Role = "INSTRUCTOR", CommissionModel = "REVENUE_SPLIT",
            BaseRate = 0.1m, IsActive = true
        });
        var invoice = new Invoice
        {
            Id = Id(), ClientId = Id(), InvoiceNumber = "FIN-03", IssueDate = start, Status = "PAID",
            TotalGross = 1000000m, TotalNet = 1000000m, OnlineFeeAmount = 100000m,
            Lines = [new InvoiceLine { ProductId = Id(), ProductTypeSnapshot = "PACKAGE",
                Quantity = 1, LineTotal = 1000000m, UnitPrice = 1000000m }]
        };
        await Rows<Invoice>("Invoices").InsertOneAsync(invoice);
        foreach (var date in new[] { start, start.AddMonths(1) })
            await Rows<Payment>("Payments").InsertOneAsync(new Payment
            {
                InvoiceId = invoice.Id!, PaymentDate = date, AmountPaid = 500000m, PaymentMethod = "CASH"
            });

        var results = await ReadAsync<System.Text.Json.JsonElement[]>(
            await client.PostAsync("/api/payroll/run?year=2025&month=3", null));
        Assert.Equal(90000m, Assert.Single(results).GetProperty("revenueCommissionEarnings").GetDecimal());
        var washout = await ReadAsync<MonthlyWashout>(
            await client.PostAsync("/api/accounting/washout?year=2025&month=3", null));
        Assert.Equal(450000m, washout.TotalSalesRevenue);
        Assert.Equal(90000m, washout.TotalPayroll);
        Assert.Equal(1L, await Rows<PayrollRun>("PayrollRuns").CountDocumentsAsync(p => p.PeriodStart == start));
    }

    [Fact]
    public async Task MonthLockBlocksBonusUntilReopened()
    {
        using var client = fixture.Client("Accountant");
        using var receptionist = fixture.Client("Receptionist");
        await Rows<MonthlyWashout>("MonthlyWashouts").InsertOneAsync(new MonthlyWashout { Year = 2025, Month = 4 });
        const string path = "/api/accounting/bonuses";
        const string toggle = "/api/accounting/washout/2025/4/lock";
        var request = new { recipientStaffName = "Lan", year = 2025, month = 4, amount = 300000, reason = "KPI" };
        Assert.Equal(HttpStatusCode.Forbidden, (await receptionist.PostAsJsonAsync(path, request)).StatusCode);
        (await client.PostAsJsonAsync(toggle, new { locked = true })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(path, request)).StatusCode);
        Assert.Equal(0L, await Rows<Bonus>("Bonuses").CountDocumentsAsync(b => b.Month == 4));

        (await client.PostAsJsonAsync(toggle, new { locked = false })).EnsureSuccessStatusCode();
        var bonus = await ReadAsync<Bonus>(await client.PostAsJsonAsync(path, request));
        var paid = await ReadAsync<Bonus>(await client.PostAsync($"{path}/{bonus.Id}/mark-paid", null));
        Assert.Equal("PAID", paid.PaidStatus);
        Assert.NotNull(paid.PaidAt);
    }

    [Fact]
    public async Task OwnerLoanRejectsConcurrentOverpaymentAndClosesOnFinalPayment()
    {
        using var admin = fixture.Client("Admin");
        using var accountant = fixture.Client("Accountant");
        var lender = Id();
        var borrower = Id();
        await Rows<OwnerProfile>("OwnerProfiles").InsertManyAsync([
            new OwnerProfile { StaffId = lender }, new OwnerProfile { StaffId = borrower }
        ]);
        var request = new { lenderStaffId = lender, borrowerStaffId = borrower, originalPrincipal = 1000000 };
        const string path = "/api/owner-loans";
        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.PostAsJsonAsync(path, request)).StatusCode);
        var loan = await ReadAsync<OwnerLoan>(await admin.PostAsJsonAsync(path, request));
        Task<HttpResponseMessage> Pay(int amount) => admin.PostAsJsonAsync($"{path}/{loan.Id}/payments",
            new { amount, year = 2025, month = 5, note = "Installment" });
        var responses = await Task.WhenAll(Pay(700000), Pay(700000));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.BadRequest);
        var closed = await ReadAsync<OwnerLoan>(await Pay(300000));
        Assert.Equal(0m, closed.OutstandingPrincipal);
        Assert.Equal("CLOSED", closed.Status);
        Assert.Equal(2L, await Rows<OwnerLoanPayment>("OwnerLoanPayments").CountDocumentsAsync(p => p.LoanId == loan.Id));
    }

    [Fact]
    public async Task ReceptionistDashboardCountsOnlyAttendedSeatsInStudioThisMonth()
    {
        using var admin = fixture.Client("Admin");
        var staffId = Id();
        await Rows<Staff>("Staff").InsertOneAsync(new Staff
        {
            Id = staffId, Name = "An", Role = "RECEPTIONIST", BaseSalary = 5000000m, IsActive = true
        });
        var start = new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (var (date, freelance) in new[] { (start, false), (start, true), (start.AddMonths(1), false) })
        {
            var sessionId = Id();
            await Rows<CalendarSession>("CalendarSessions").InsertOneAsync(new CalendarSession
            {
                Id = sessionId, StartTime = date, EndTime = date.AddHours(1), Status = "COMPLETED", IsFreelance = freelance
            });
            foreach (var status in new[] { "ARRIVED", "BOOKED" })
                await Rows<Attendance>("Attendances").InsertOneAsync(new Attendance
                {
                    CalendarSessionId = sessionId, ClientId = Id(), Quantity = 2, Status = status
                });
        }
        var dashboard = await ReadAsync<System.Text.Json.JsonElement>(await admin.GetAsync(
            $"/api/receptionist-kpi/dashboard?year=2025&month=6&staffId={staffId}&date=2025-06-01"));
        Assert.Equal(2, dashboard.GetProperty("teamAttendanceCount").GetInt32());
        Assert.Equal(5000000m, dashboard.GetProperty("baseSalaryAmount").GetDecimal());
    }
}
