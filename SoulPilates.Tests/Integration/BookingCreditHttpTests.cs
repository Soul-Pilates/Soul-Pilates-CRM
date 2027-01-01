using System.Net.Http.Json;
using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Driver;

namespace SoulPilates.Tests.Integration;

[Collection("API host")]
public sealed class BookingCreditHttpTests(PeopleHttpFixture fixture) : IClassFixture<PeopleHttpFixture>
{
    private static string Id() => ObjectId.GenerateNewId().ToString();

    [Fact]
    public async Task Override_preserves_omitted_class_details_and_status_for_unassigned_session()
    {
        var sessions = fixture.Db.GetCollection<CalendarSession>("CalendarSessions");
        var start = DateTime.UtcNow.AddDays(-1);
        var id = Id();
        await sessions.InsertOneAsync(new CalendarSession
        {
            Id = id, ClassBlueprintId = Id(), ClassName = "Mat", Capacity = 6,
            StartTime = start, EndTime = start.AddHours(1), Status = "COMPLETED",
            FocusArea = "CORE", DifficultyLevel = "ADVANCED", IsPublic = false
        });

        using var admin = fixture.Client("Admin");
        var response = await admin.PatchAsJsonAsync($"/api/scheduling/session/{id}/override",
            new { className = "Mat flow", capacity = 6, startTime = start, endTime = start.AddHours(1) });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());

        var saved = await sessions.Find(s => s.Id == id).SingleAsync();
        Assert.Equal("Mat flow", saved.ClassName);
        Assert.Equal("CORE", saved.FocusArea);
        Assert.Equal("ADVANCED", saved.DifficultyLevel);
        Assert.Equal("COMPLETED", saved.Status);
        Assert.False(saved.IsPublic);
        Assert.Null(saved.InstructorId);
    }

    [Fact]
    public async Task Walk_in_referral_discount_reconciles_invoice_line_and_payment()
    {
        var sessionId = Id();
        var clientId = Id();
        var start = DateTime.UtcNow.AddDays(1);
        await fixture.Db.GetCollection<CalendarSession>("CalendarSessions").InsertOneAsync(new CalendarSession
        {
            Id = sessionId, ClassBlueprintId = Id(), ClassName = "Private", Format = "PRIVATE",
            Capacity = 1, DropInPrice = 500_000m, StartTime = start, EndTime = start.AddHours(1)
        });
        await fixture.Db.GetCollection<Client>("Clients").InsertOneAsync(new Client { Id = clientId, FullName = "Mai" });
        using var admin = fixture.Client("Admin");
        var response = await admin.PostAsJsonAsync("/api/scheduling/walk-in-checkout",
            new { clientId, sessionId, amount = 450_000m, referralDiscountPct = 0.10m, paymentMethod = "CASH" });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());

        var invoice = await fixture.Db.GetCollection<Invoice>("Invoices").Find(i => i.ClientId == clientId).SingleAsync();
        var line = Assert.Single(invoice.Lines);
        Assert.Equal(500_000m, line.UnitPrice);
        Assert.Equal(50_000m, line.LineDiscount);
        Assert.Equal(450_000m, line.LineTotal);
        Assert.Equal(line.LineTotal, invoice.TotalNet);
        Assert.Equal("PAID", invoice.Status);
    }

    [Fact]
    public async Task Credit_settlement_and_repeated_cancellation_refund_once_and_promote_the_waitlist()
    {
        var clientId = Id();
        var sessionId = Id();
        var packageId = Id();
        var nextId = Id();
        using var admin = fixture.Client("Admin");
        using var customer = fixture.Client("Customer", clientId);
        var sessions = fixture.Db.GetCollection<CalendarSession>("CalendarSessions");
        var packages = fixture.Db.GetCollection<ClientPackage>("ClientPackages");
        var waitlist = fixture.Db.GetCollection<WaitlistEntry>("Waitlist");
        var start = DateTime.UtcNow.AddDays(10);
        await sessions.InsertOneAsync(new CalendarSession
        {
            Id = sessionId, ClassBlueprintId = Id(), ClassName = "Morning group", Capacity = 1,
            StartTime = start, EndTime = start.AddHours(1), DropInPrice = 200000
        });
        await fixture.Db.GetCollection<Client>("Clients").InsertOneAsync(new Client { Id = clientId, FullName = "Mai" });
        await packages.InsertOneAsync(new ClientPackage
        {
            Id = packageId, ClientId = clientId, TotalCredits = 10, CreditsRemaining = 10,
            ActivationDate = DateTime.UtcNow.AddDays(-1)
        });

        var added = await admin.PostAsJsonAsync($"/api/scheduling/session/{sessionId}/add-student",
            new { clientId, clientName = "Mai" });
        added.EnsureSuccessStatusCode();
        var booking = (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();
        var paid = await admin.PostAsJsonAsync($"/api/scheduling/booking/{booking}/collect-payment",
            new { paymentMethod = "PACKAGE_CREDIT", amount = 0 });
        Assert.True(paid.IsSuccessStatusCode, await paid.Content.ReadAsStringAsync());
        Assert.Equal(9, (await packages.Find(p => p.Id == packageId).SingleAsync()).CreditsRemaining);
        var invoice = await fixture.Db.GetCollection<Invoice>("Invoices")
            .Find(i => i.Lines.Any(l => l.AttendanceId == booking)).SingleAsync();
        Assert.Equal("PAID", invoice.Status);
        Assert.Equal(0m, invoice.TotalNet);

        await waitlist.InsertOneAsync(new WaitlistEntry { ClientId = nextId, CalendarSessionId = sessionId });
        for (var i = 0; i < 2; i++)
        {
            var cancelled = await customer.PostAsJsonAsync($"/api/customer/cancel-booking/{booking}", new { });
            Assert.True(cancelled.IsSuccessStatusCode, await cancelled.Content.ReadAsStringAsync());
        }

        var mine = await customer.GetFromJsonAsync<ClientPackage[]>("/api/customer/my-packages");
        Assert.Equal(10, Assert.Single(mine!).CreditsRemaining);
        var promoted = await waitlist.Find(e => e.CalendarSessionId == sessionId).SingleAsync();
        Assert.Equal("PROMOTED", promoted.Status);
        var reservation = await fixture.Db.GetCollection<Attendance>("Attendances")
            .Find(a => a.Id == promoted.PromotedAttendanceId).SingleAsync();
        Assert.Equal(nextId, reservation.ClientId);
        Assert.Equal("RESERVED", reservation.Status);
        Assert.Equal(1, (await sessions.Find(s => s.Id == sessionId).SingleAsync()).CurrentBookings);
    }

    [Fact]
    public async Task Ledger_history_resolves_POS_references_and_preserves_unlinked_entries()
    {
        using var admin = fixture.Client("Admin");
        var packageId = Id();
        var sessionId = Id();
        var attendanceId = Id();
        var clientId = Id();
        await fixture.Db.GetCollection<ClientPackage>("ClientPackages")
            .InsertOneAsync(new ClientPackage { Id = packageId, ClientId = clientId });
        await fixture.Db.GetCollection<CalendarSession>("CalendarSessions")
            .InsertOneAsync(new CalendarSession { Id = sessionId, ClassName = "Morning group" });
        await fixture.Db.GetCollection<Attendance>("Attendances")
            .InsertOneAsync(new Attendance { Id = attendanceId, CalendarSessionId = sessionId, ClientId = clientId });
        var references = new[] { attendanceId, "pos-collect-" + attendanceId, "pos-walkin-" + sessionId, "import" };
        await fixture.Db.GetCollection<PackageLedgerLog>("PackageLedgerLogs").InsertManyAsync(
            references.Select(reference => new PackageLedgerLog
            {
                PackageInstanceId = packageId, ReferenceAttendanceId = reference, Notes = reference
            }));

        var history = await admin.GetFromJsonAsync<JsonElement>($"/api/wallet/{packageId}/sessions");
        var entries = history.GetProperty("entries").EnumerateArray()
            .ToDictionary(e => e.GetProperty("note").GetString()!, e => e.GetProperty("className").GetString());
        foreach (var reference in references.Take(3)) Assert.Equal("Morning group", entries[reference]);
        Assert.Null(entries["import"]);
    }

    [Fact]
    public async Task Freeze_extends_expiry_without_changing_credits()
    {
        var id = Id();
        var expiry = DateTime.UtcNow.Date.AddDays(20);
        var packages = fixture.Db.GetCollection<ClientPackage>("ClientPackages");
        await packages.InsertOneAsync(new ClientPackage
        {
            Id = id, ClientId = Id(), ExpiryDate = expiry, TotalCredits = 8, CreditsRemaining = 8
        });
        using var admin = fixture.Client("Admin");
        var result = await admin.PostAsJsonAsync($"/api/wallet/{id}/freeze", new { daysToFreeze = 7 });
        result.EnsureSuccessStatusCode();

        var package = await packages.Find(p => p.Id == id).SingleAsync();
        Assert.Equal("FROZEN", package.Status);
        Assert.Equal(expiry.AddDays(7), package.ExpiryDate);
        Assert.Equal(8, package.CreditsRemaining);
        var freeze = await fixture.Db.GetCollection<PackageFreeze>("PackageFreezes")
            .Find(f => f.PackageInstanceId == id).SingleAsync();
        Assert.Equal(7, freeze.DaysAddedToExpiry);
    }

    [Fact]
    public async Task Admin_reschedule_moves_seats_and_invoice_link_to_replacement_booking()
    {
        var source = Id();
        var target = Id();
        var original = Id();
        var client = Id();
        var sessions = fixture.Db.GetCollection<CalendarSession>("CalendarSessions");
        var bookings = fixture.Db.GetCollection<Attendance>("Attendances");
        var invoices = fixture.Db.GetCollection<Invoice>("Invoices");
        var start = DateTime.UtcNow.AddDays(5);
        await sessions.InsertManyAsync([
            new CalendarSession { Id = source, StartTime = start, Capacity = 2, CurrentBookings = 2 },
            new CalendarSession { Id = target, StartTime = start.AddDays(1), Capacity = 2 }
        ]);
        await bookings.InsertOneAsync(new Attendance
        {
            Id = original, ClientId = client, CalendarSessionId = source, Quantity = 2
        });
        await invoices.InsertOneAsync(new Invoice
        {
            ClientId = client, InvoiceNumber = "MOVE", TotalNet = 300000,
            Lines = [new InvoiceLine { ProductId = Id(), AttendanceId = original, CalendarSessionId = source }]
        });
        using var admin = fixture.Client("Admin");
        var result = await admin.PostAsJsonAsync($"/api/scheduling/booking/{original}/reschedule",
            new { newSessionId = target });
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync());

        var replacement = await bookings.Find(a => a.RescheduledFromAttendanceId == original).SingleAsync();
        Assert.Equal(target, replacement.CalendarSessionId);
        Assert.Equal("RESCHEDULED", (await bookings.Find(a => a.Id == original).SingleAsync()).Status);
        Assert.Equal(0, (await sessions.Find(s => s.Id == source).SingleAsync()).CurrentBookings);
        Assert.Equal(2, (await sessions.Find(s => s.Id == target).SingleAsync()).CurrentBookings);
        var invoice = await invoices.Find(i => i.ClientId == client).SingleAsync();
        Assert.Equal(replacement.Id, Assert.Single(invoice.Lines).AttendanceId);
        Assert.Equal(300000m, invoice.TotalNet);
    }

    [Fact]
    public async Task Missing_invoice_product_rejects_credit_payment_before_debit_or_seat_change()
    {
        var client = Id();
        var session = Id();
        var booking = Id();
        var packages = fixture.Db.GetCollection<ClientPackage>("ClientPackages");
        var bookings = fixture.Db.GetCollection<Attendance>("Attendances");
        await fixture.Db.GetCollection<CalendarSession>("CalendarSessions").InsertOneAsync(new CalendarSession
        {
            Id = session, StartTime = DateTime.UtcNow.AddDays(1), Capacity = 2, CurrentBookings = 2
        });
        await bookings.InsertOneAsync(new Attendance
        {
            Id = booking, ClientId = client, CalendarSessionId = session, Quantity = 2, PaymentMethod = "PAY_AT_STUDIO"
        });
        await packages.InsertOneAsync(new ClientPackage
        {
            ClientId = client, CreditsRemaining = 10, TotalCredits = 10, ActivationDate = DateTime.UtcNow.AddDays(-1)
        });

        using var admin = fixture.Client("Admin");
        var result = await admin.PostAsJsonAsync($"/api/scheduling/booking/{booking}/collect-payment",
            new { paymentMethod = "PACKAGE_CREDIT", attendingSeats = 1 });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, result.StatusCode);
        Assert.Equal(10, (await packages.Find(p => p.ClientId == client).SingleAsync()).CreditsRemaining);
        var unchanged = await bookings.Find(a => a.Id == booking).SingleAsync();
        Assert.Equal(2, unchanged.Quantity);
        Assert.Equal("PAY_AT_STUDIO", unchanged.PaymentMethod);
    }
}
