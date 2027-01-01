using SoulPilates.Persistence.MongoDB;
using SoulPilates.Modules.Billing.Infrastructure.Documents;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.SharedKernel.Exceptions;
using SoulPilates.Tests.Fixtures;
using SoulPilates.Tests.TestHelpers;

namespace SoulPilates.Tests.Services;

public class OnlinePaymentTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoDbContext db;
    private readonly InvoiceService invoices;
    private readonly SchedulingService schedule;
    private readonly PaymentService service;
    private readonly PaymentService sePay;
    private static readonly SePay Config = new("970422", "0123456789", "TEST", "MBBank", "test-secret");
    private readonly Simulated gateway = new();
    private static string Id() => ObjectId.GenerateNewId().ToString();
    private readonly string client = Id(), staff = Id(), booking = Id(), session = Id();
    private IMongoCollection<T> Rows<T>(string name) => db.GetCollection<T>(name);
    private IMongoCollection<Attendance> Bookings => Rows<Attendance>("Attendances");
    private IMongoCollection<PayOsAttempt> Orders => Rows<PayOsAttempt>("PayOsAttempts");
    private IMongoCollection<Invoice> Bills => Rows<Invoice>("Invoices");
    private IMongoCollection<Payment> Payments => Rows<Payment>("Payments");
    private IMongoCollection<CalendarSession> Sessions => Rows<CalendarSession>("CalendarSessions");
    private IMongoCollection<GlobalSettings> Settings => Rows<GlobalSettings>("Settings");
    private IMongoCollection<PaymentReview> Reviews => Rows<PaymentReview>("PaymentReviews");

    public OnlinePaymentTests(MongoFixture fixture)
    {
        db = new(Options.Create(new MongoDbSettings { DatabaseName = "payos_test_" + Guid.NewGuid().ToString("N"),
            ConnectionString = fixture.ConnectionString }));
        var settings = AccountingFixtureServices.Settings(db);
        var notifications = new NoOpNotificationPublisher();
        var audit = new NoOpAuditLogger();
        var email = new NoOpEmailService();
        var wallet = new NoOpWalletService();
        invoices = AccountingFixtureServices.Invoices(db, new Renderer(), email, AccountingFixtureServices.Inventory(db, notifications), audit);
        service = AccountingFixtureServices.Payments(db, settings, NullLogger<PaymentService>.Instance, audit, notifications, invoices, wallet, email, gateway);
        sePay = AccountingFixtureServices.Payments(db, settings, NullLogger<PaymentService>.Instance, audit, notifications, invoices, wallet, email, gateway, Config);
        schedule = new(db.Database, new BookingInvoices(db.Database, new InvoicePayments(db.Database, new FinanceInvoices(db.Database))), new BookingPayments(db.Database),
            new StaffDirectory(db.Database), new BookingPackages(db.Database), new ClientDirectory(db.Database),
            new ProductService(db.Database), new RosterAccounts(db.Database), new InstructorPayout(),
            wallet, null!, new BookingNotifications(notifications), email, settings, invoices);
    }

    public async Task InitializeAsync()
    {
        await Settings.InsertOneAsync(new GlobalSettings { OnlinePaymentFeePercentage = 8, DepositPercentage = 30 });
        await Sessions.InsertOneAsync(new CalendarSession { Id = session, Capacity = 4, CurrentBookings = 1,
            StartTime = DateTime.UtcNow.AddDays(1), DropInPrice = 500000, ClassBlueprintId = Id() });
        await Bookings.InsertOneAsync(new Attendance { Id = booking, ClientId = client, CalendarSessionId = session,
            Status = "RESERVED", ReservedAt = DateTime.UtcNow });
    }
    [Fact]
    public async Task Invoice_numbers_seed_from_highest_and_are_unique_across_concurrent_writers()
    {
        var date = new DateTime(2026, 12, 31, 17, 1, 0, DateTimeKind.Utc);
        await Bills.InsertOneAsync(new Invoice { ClientId = client, IssueDate = date, InvoiceNumber = "SP-INV-270101-0040" });
        var created = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
            invoices.CreateInvoiceAsync(new Invoice { ClientId = client, IssueDate = date })));
        Assert.Equal(Enumerable.Range(41, 20).Select(n => $"SP-INV-270101-{n:D4}"),
            created.Select(x => x.InvoiceNumber).OrderBy(x => x));
        await Assert.ThrowsAsync<MongoWriteException>(() => Bills.InsertOneAsync(
            new Invoice { ClientId = client, InvoiceNumber = created[0].InvoiceNumber }));
    }

    [Fact]
    public async Task Concurrent_check_in_and_pos_cannot_issue_two_invoices_for_one_booking()
    {
        await Bookings.UpdateOneAsync(a => a.Id == booking, Builders<Attendance>.Update
            .Set(a => a.Status, "CHECKED_IN").Set(a => a.PaymentMethod, "PAY_AT_STUDIO"));
        async Task<bool> Issue()
        {
            try
            {
                await invoices.CreateInvoiceAsync(new Invoice { ClientId = client,
                    Lines = [new InvoiceLine { AttendanceId = booking, ProductId = Id(), Quantity = 1, UnitPrice = 10000 }] });
                return true;
            }
            catch (InvalidOperationException ex) when (ex.Message == "INVOICE.BOOKING_ALREADY_INVOICED") { return false; }
        }
        var results = await Task.WhenAll(Issue(), Issue());
        Assert.Single(results, success => success);
        Assert.Equal(1, await Bills.CountDocumentsAsync(_ => true));
    }

    [Fact]
    public async Task SePay_retry_deposit_balance_share_invoice_and_are_searchable()
    {
        var first = (await sePay.CreateIntentAsync(booking, "SEPAY_FULL", client)).Link!;
        var deposit = (await sePay.CreateIntentAsync(booking, "SEPAY_DEPOSIT", client)).Link!;
        var stem = first.Qr!.Description![..^3];
        Assert.Equal(stem + "001", first.Qr.Description);
        Assert.Equal(stem + "002", deposit.Qr!.Description);
        Assert.False(await Bills.Find(_ => true).AnyAsync());
        Assert.True(await sePay.ReceiveSePayAsync(Transfer(deposit, 11)));
        var bill = await Bills.Find(_ => true).SingleAsync();
        Assert.Equal($"SP-INV-{stem.Substring(2, 6)}-{stem[^4..]}", bill.InvoiceNumber);
        var balance = await sePay.BalanceAsync(booking, null, staff, "QR", 350000);
        Assert.Equal(stem + "003", balance.Qr!.Description);
        Assert.True(await sePay.ReceiveSePayAsync(Transfer(balance, 12) with { ReferenceCode = "FT123456" }));
        var detail = await invoices.GetInvoiceDetailAsync(bill.Id!);
        Assert.Contains(detail!.Payments, x => x.SePayCode == balance.Qr.Description && x.BankReference == "FT123456");
        foreach (var term in new[] { first.Qr.Description, deposit.Qr.Description, balance.Qr.Description, "ft123456" })
            Assert.Equal(bill.Id, Assert.Single((await invoices.ListInvoicesAsync(new() { Search = term })).Items).Id);
    }

    [Fact]
    public void SePay_requires_signed_raw_bytes_and_recent_timestamp()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var bytes = System.Text.Encoding.UTF8.GetBytes(now + ".{}");
        var signature = "sha256=" + Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData("test-secret"u8, bytes));
        Assert.True(Config.Authenticate(now, signature, "{}"u8.ToArray()));
        Assert.False(Config.Authenticate(now, signature, "{ }"u8.ToArray()));
        Assert.False(Config.Authenticate("0", signature, "{}"u8.ToArray()));
        Assert.False(new SePay("970422", "123", null, "MB", "").Enabled);
    }

    private static SePay.Transfer Transfer(PayOsLink link, long id) => new(id, "MBBank", "0123456789",
        link.Qr!.Description, "in", link.Amount, DateTime.UtcNow.AddHours(7).ToString("yyyy-MM-dd HH:mm:ss"));

    [Fact]
    public void SePay_accepts_minute_precision_in_creation_minute()
    {
        var created = new DateTime(2026, 12, 31, 10, 38, 19, 925, DateTimeKind.Utc);
        var order = new PayOsAttempt { Purpose = "BALANCE", CreatedAt = created, ExpiresAt = created.AddMinutes(15) };
        Assert.True(Config.IsWithinPaymentWindow("2026-12-31 17:38:00", order));
        Assert.True(Config.IsWithinPaymentWindow("2026-12-31 17:38:50", order));
        Assert.False(Config.IsWithinPaymentWindow("2026-12-31 17:37:00", order));
        Assert.False(Config.IsWithinPaymentWindow("2026-12-31 17:38:10", order));
        Assert.False(Config.IsWithinPaymentWindow("2026-12-31 17:53:20", order));
        Assert.False(Config.IsWithinPaymentWindow(null, order));
        order.CreatedAt = created.Date.AddHours(10).AddMinutes(38).AddSeconds(59).AddMilliseconds(999);
        order.ExpiresAt = created.Date.AddHours(10).AddMinutes(53);
        Assert.True(Config.IsWithinPaymentWindow("2026-12-31 17:38:00", order));
        Assert.False(Config.IsWithinPaymentWindow("2026-12-31 17:38:01", order));
        Assert.True(Config.IsWithinPaymentWindow("2026-12-31 17:38:59", order));
        Assert.False(Config.IsWithinPaymentWindow("2026-12-31 17:53:00", order));
    }

    [Fact]
    public async Task SePay_staff_balance_simulated_in_same_minute_completes_invoice_once()
    {
        var deposit = (await sePay.CreateIntentAsync(booking, "SEPAY_DEPOSIT", client)).Link!;
        Assert.True(await sePay.ReceiveSePayAsync(Transfer(deposit, 1)));
        var balance = await sePay.BalanceAsync(booking, null, staff, "QR", 350000);
        var order = await Orders.Find(x => x.OrderCode == balance.OrderCode).SingleAsync();
        var receipt = Transfer(balance, 2) with {
            TransactionDate = order.CreatedAt.AddHours(7).ToString("yyyy-MM-dd HH:mm:00")
        };
        Assert.True(await sePay.ReceiveSePayAsync(receipt));
        Assert.True(await sePay.ReceiveSePayAsync(receipt));
        Assert.Equal("PAID", (await Bills.Find(x => x.Id == order.InvoiceId).SingleAsync()).Status);
        Assert.Equal(2, await Payments.CountDocumentsAsync(x => x.InvoiceId == order.InvoiceId));
    }

    [Fact]
    public async Task SePay_deposit_balance_replay_and_recipient_checks()
    {
        var qr = (await sePay.CreateIntentAsync(booking, "SEPAY_DEPOSIT", client)).Link!;
        Assert.Null(qr.CheckoutUrl);
        Assert.Equal("SP" + qr.OrderCode, qr.Qr!.Description);
        var tx = Transfer(qr, 1);
        Assert.False(await sePay.ReceiveSePayAsync(tx with { Id = 2, TransferAmount = 1 }));
        Assert.False(await sePay.ReceiveSePayAsync(tx with { Id = 3, AccountNumber = "wrong" }));
        Assert.False(await sePay.ReceiveSePayAsync(tx with { Id = 4, TransferType = "out" }));
        Assert.False(await Payments.Find(_ => true).AnyAsync());
        Assert.All(await Task.WhenAll(sePay.ReceiveSePayAsync(tx), sePay.ReceiveSePayAsync(tx)), x => Assert.True(x));
        var balance = await sePay.BalanceAsync(booking, client, null, "QR", null);
        Assert.Equal(balance.OrderCode, (await sePay.BalanceAsync(booking, client, null, "QR", null)).OrderCode);
        var results = await Task.WhenAll(sePay.ReceiveSePayAsync(Transfer(balance, 5)), sePay.ReceiveSePayAsync(Transfer(balance, 6)));
        Assert.Single(results, accepted => accepted);
        Assert.Equal(2, await Payments.CountDocumentsAsync(x => x.PaymentMethod == "SEPAY"));
    }

    [Fact]
    public async Task SePay_late_transfer_does_not_pay_replacement()
    {
        var first = (await sePay.CreateIntentAsync(booking, "SEPAY_DEPOSIT", client)).Link!;
        var replacement = (await sePay.CreateIntentAsync(booking, "SEPAY_FULL", client)).Link!;
        Assert.False(await sePay.ReceiveSePayAsync(Transfer(first, 1)));
        Assert.True(await Reviews.Find(x => x.Provider == "SEPAY").AnyAsync());
        Assert.True(await sePay.ReceiveSePayAsync(Transfer(replacement, 2)));
        Assert.Equal("SEPAY_FULL", (await Bookings.Find(x => true).SingleAsync()).PaymentMethod);
    }

    public Task DisposeAsync() => db.Database.Client.DropDatabaseAsync(db.Database.DatabaseNamespace.DatabaseName);
    private sealed class Renderer : IDocumentRenderer
    {
        public byte[] Render<T>(IRenderableDocument<T> document, T model) => [];
    }

    private sealed class Simulated : IPayOsGateway
    {
        public bool Enabled = true, Offline, IgnoreCancel;
        public Dictionary<long, PayOsResult> State = [];
        public Task<PayOsStatus> StatusAsync() => Task.FromResult(new PayOsStatus(Enabled, true, "https://example.org/result"));
        public Task<PayOsStatus> ConfigureAsync(PayOsOptions options) => throw new NotSupportedException();
        public Task<PayOsResult> CreateAsync(PayOsAttempt a)
        {
            var result = new PayOsResult(a.OrderCode, Id(), a.Amount, "PENDING", 0, CheckoutUrl: "https://pay.payos.vn/mock");
            State.Add(a.OrderCode, result);
            return Task.FromResult(result);
        }
        public Task<PayOsResult> LookupAsync(long id, bool cancel = false)
        {
            if (Offline) throw new HttpRequestException();
            if (cancel && !IgnoreCancel && State[id].Status == "PENDING") State[id] = State[id] with { Status = "CANCELLED" };
            return Task.FromResult(State[id]);
        }
        public Task<PayOsReceipt?> VerifyAsync(JsonElement payload) => Task.FromResult(payload.Deserialize<PayOsReceipt>());
        public JsonElement Pay(long id, decimal? paid = null, string? reference = null)
        {
            var result = State[id];
            var amount = paid ?? result.Amount;
            var tx = reference ?? Id();
            State[id] = result with { Status = "PAID", AmountPaid = amount, Reference = tx };
            return JsonSerializer.SerializeToElement(new PayOsReceipt(id, result.LinkId, amount, tx));
        }
    }

    [Fact]
    public async Task Switching_booking_qr_keeps_deadline_and_rejects_stale_cancellation()
    {
        var first = (await service.CreateIntentAsync(booking, "PAYOS_DEPOSIT", client)).Link!;
        var second = (await service.CreateIntentAsync(booking, "PAYOS_FULL", client)).Link!;
        Assert.Equal("CANCELLED", gateway.State[first.OrderCode].Status);
        Assert.Equal(500000m, second.Amount);
        Assert.Equal(first.ExpiresAt.Ticks / 10000, second.ExpiresAt.Ticks / 10000);
        Assert.Equal("CANCELLED", await service.CancelBookingQrAsync(booking, first.OrderCode, client, null));
        Assert.Equal("PENDING", gateway.State[second.OrderCode].Status);
        Assert.Equal(second.OrderCode, (await service.CreateIntentAsync(booking, "PAYOS_FULL", client)).Link!.OrderCode);
        var third = (await service.CreateIntentAsync(booking, "PAYOS_DEPOSIT", client)).Link!;
        Assert.Equal("CANCELLED", gateway.State[second.OrderCode].Status);
        Assert.Equal(150000m, third.Amount);
        Assert.Equal(1, (await Sessions.Find(_ => true).SingleAsync()).CurrentBookings);
        Assert.Empty(await Bills.Find(_ => true).ToListAsync());
    }

    [Fact]
    public async Task Guest_cancel_requires_token_and_allows_another_method()
    {
        await Settings.UpdateOneAsync(x => true, Builders<GlobalSettings>.Update.Set(x => x.AllowGuestCheckout, true));
        await Bookings.UpdateOneAsync(x => true, Builders<Attendance>.Update.Set(x => x.GuestCheckoutToken, "owner"));
        var id = (await service.CreateIntentAsync(booking, "PAYOS_FULL", null, "owner")).Link!.OrderCode;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CancelBookingQrAsync(booking, id, null, "other"));
        Assert.Equal("PENDING", gateway.State[id].Status);
        Assert.Equal("CANCELLED", await service.CancelBookingQrAsync(booking, id, null, "owner"));
        var held = await Bookings.Find(_ => true).SingleAsync();
        Assert.Equal("RESERVED", held.Status);
        Assert.Null(held.PaymentMethod);
        Assert.NotNull(held.CheckoutExpiresAt);
        Assert.Equal(0, (await service.CreateIntentAsync(booking, "PAY_AT_STUDIO", null, "owner")).Amount);
    }

    [Fact]
    public async Task Unreachable_bank_blocks_switch_and_paid_order_wins_cancel_race()
    {
        var first = (await service.CreateIntentAsync(booking, "PAYOS_DEPOSIT", client)).Link!;
        gateway.Offline = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => service.CreateIntentAsync(booking, "PAYOS_FULL", client));
        gateway.Offline = false;
        gateway.IgnoreCancel = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateIntentAsync(booking, "PAYOS_FULL", client));
        Assert.Equal("PENDING", gateway.State[first.OrderCode].Status);
        gateway.Pay(first.OrderCode);
        Assert.Equal("PAID", await service.CancelBookingQrAsync(booking, first.OrderCode, client, null));
        var retry = await service.CreateIntentAsync(booking, "PAYOS_FULL", client);
        Assert.Equal("PAYOS_DEPOSIT", retry.ConfirmedPaymentMethod);
        Assert.Equal(first.OrderCode, retry.Link!.OrderCode);
        Assert.Single(gateway.State);
        Assert.Equal("PARTIAL", (await Bills.Find(_ => true).SingleAsync()).Status);
        Assert.Equal("BOOKED", (await Bookings.Find(_ => true).SingleAsync()).Status);
    }

    [Fact]
    public async Task Cash_undo_preserves_deposit_and_allows_one_new_qr_settlement()
    {
        var clients = Rows<Client>("Clients");
        await clients.InsertOneAsync(new Client { Id = client, FullName = "Demo", LifetimeValue = 100 });
        await Deposit();
        await Cash();
        var paid = await Cash("CASH");
        var order = await Orders.Find(o => o.OrderCode == paid.OrderCode).SingleAsync();
        Task Undo() => service.UndoCashBalanceAsync(order.InvoiceId, order.PaymentId, staff, "Wrong button");
        var detail = await invoices.GetInvoiceDetailAsync(order.InvoiceId);
        Assert.Equal(order.PaymentId, detail!.Payments.Single(p => p.CanUndoCashBalance).Id);
        await Task.WhenAll(Undo(), Undo());
        var reopened = await invoices.GetInvoiceDetailAsync(order.InvoiceId);
        Assert.Equal("PARTIAL", reopened!.Status);
        Assert.Equal(150000m, reopened.TotalPaid);
        Assert.Equal(350000m, reopened.BalanceDue);
        Assert.Equal(150100m, (await clients.Find(_ => true).SingleAsync()).LifetimeValue);
        Assert.Equal(350000m, (await Bookings.Find(_ => true).SingleAsync()).AmountDueAtStudio);
        Assert.Equal(-350000m, reopened.Payments.Single(p => p.ReversesPaymentId == order.PaymentId).AmountPaid);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            invoices.UpdatePaymentMethodAsync(order.InvoiceId, order.PaymentId, "PAYOS", "wrong"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Cash("CASH"));
        var qr = await Qr();
        Assert.Equal(350000m, qr.Amount);
        await service.WebhookAsync(gateway.Pay(qr.OrderCode));
        await Undo();
        await CheckPaid();
        Assert.Equal(500100m, (await clients.Find(_ => true).SingleAsync()).LifetimeValue);
        Assert.Equal(4, await Payments.CountDocumentsAsync(_ => true));
    }

    [Fact]
    public async Task Cannot_undo_deposit_or_bank_payment()
    {
        var deposit = await Deposit();
        var original = await Orders.Find(x => x.OrderCode == deposit.OrderCode).SingleAsync();
        Task Undo(PayOsAttempt o) => service.UndoCashBalanceAsync(o.InvoiceId, o.PaymentId, staff, "test");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Undo(original));
        var qr = await Qr();
        await service.WebhookAsync(gateway.Pay(qr.OrderCode));
        var bank = await Orders.Find(x => x.OrderCode == qr.OrderCode).SingleAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Undo(bank));
        await CheckPaid();
    }

    [Fact]
    public async Task Cannot_undo_cash_after_refund()
    {
        await Deposit();
        await Cash();
        var paid = await Cash("CASH");
        var order = await Orders.Find(o => o.OrderCode == paid.OrderCode).SingleAsync();
        await invoices.RefundInvoiceAsync(order.InvoiceId, 50000, "CASH", "refund");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UndoCashBalanceAsync(order.InvoiceId, order.PaymentId, staff, "wrong"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Qr());
    }

    private async Task<PayOsLink> Deposit()
    {
        var order = (await service.CreateIntentAsync(booking, "PAYOS_DEPOSIT", client)).Link!;
        Assert.Equal(150000, order.Amount);
        Assert.True(await service.WebhookAsync(gateway.Pay(order.OrderCode)));
        Assert.Equal("PARTIAL", (await Bills.Find(_ => true).SingleAsync()).Status);
        return order;
    }
    private Task<PayOsLink> Qr() => service.BalanceAsync(booking, client, null, "QR", null);
    private Task<PayOsLink> Cash(string method = "PREPARE_CASH") => service.BalanceAsync(booking, null, staff, method, 350000);
    private async Task CheckPaid()
    {
        var invoice = await Bills.Find(_ => true).SingleAsync();
        Assert.Equal("PAID", invoice.Status);
        Assert.Equal(500000m, invoice.TotalNet);
        Assert.Equal(0m, invoice.OnlineFeeAmount);
        Assert.Equal(500000m, (await Payments.Find(p => p.InvoiceId == invoice.Id).ToListAsync()).Sum(x => x.AmountPaid));
        var a = await Bookings.Find(_ => true).SingleAsync();
        Assert.Equal("BOOKED", a.Status);
        Assert.Equal(0m, a.AmountDueAtStudio);
        Assert.Equal(500000m, a.AmountPaid);
        Assert.Equal(1, (await Sessions.Find(_ => true).SingleAsync()).CurrentBookings);
    }

    [Fact]
    public async Task Shared_balance_uses_snapshot_and_one_original_invoice()
    {
        var order = await Deposit();
        await Sessions.UpdateOneAsync(x => true, Builders<CalendarSession>.Update.Set(s => s.DropInPrice, 800000));
        await Settings.UpdateOneAsync(x => true, Builders<GlobalSettings>.Update.Set(s => s.DepositPercentage, 10));
        var links = await Task.WhenAll(Qr(), service.BalanceAsync(booking, null, staff, "QR", 350000), Qr());
        Assert.Single(links.DistinctBy(l => l.OrderCode));
        Assert.Equal(350000, links.First().Amount);
        Assert.NotEqual(order.OrderCode, links.First().OrderCode);
        var receipt = gateway.Pay(links.First().OrderCode);
        gateway.Enabled = false;
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => service.WebhookAsync(receipt)));
        await CheckPaid();
        Assert.Equal(2, await Payments.CountDocumentsAsync(p => true));
        Assert.Equal("PAID", (await Qr()).Status);
        Assert.False(await Reviews.Find(_ => true).AnyAsync());
    }

    [Fact]
    public async Task Pos_requires_cancellation_and_same_collector_and_rejects_alternate_paths()
    {
        await Deposit();
        var qr = await Qr();
        var invoice = await Bills.Find(_ => true).SingleAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => invoices.AddPaymentAsync(invoice.Id!, new Payment { AmountPaid = 350000 }));
        await Assert.ThrowsAsync<BusinessRuleException>(() => schedule.CollectStudioPaymentAsync(booking, 350000, "CASH", null, invoices));
        await Assert.ThrowsAsync<InvalidOperationException>(() => invoices.CreateInvoiceAsync(new Invoice { ClientId = client, Lines = invoice.Lines }));
        gateway.Offline = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => Cash());
        gateway.Offline = false;
        Assert.Equal("CASH_READY", (await Cash()).Status);
        Assert.Equal("CANCELLED", gateway.State[qr.OrderCode].Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Qr());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.BalanceAsync(booking, null, Id(), "CASH", 350000));
        await Task.WhenAll(Cash("CASH"), Cash("CASH"));
        await service.WebhookAsync(gateway.Pay(qr.OrderCode));
        await CheckPaid();
        var payment = await Payments.Find(p => p.PaymentMethod == "CASH").SingleAsync();
        Assert.Equal(staff, payment.LoggedByUserId);
        Assert.Equal(350000, (await Reviews.Find(_ => true).SingleAsync()).Amount);
    }

    [Fact]
    public async Task Reopen_balance_restores_cash_hold_and_only_owner_can_switch_back_to_qr()
    {
        await Deposit();
        var first = await Qr();
        var hold = await Cash();
        Task<PayOsLink> Reopen(string actor, long? code = null) =>
            service.BalanceAsync(booking, null, actor, "QR", 350000, code);
        Assert.Equal("CANCELLED", gateway.State[first.OrderCode].Status);
        Assert.Equal(hold.OrderCode, (await Reopen(staff)).OrderCode);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Reopen(Id(), hold.OrderCode));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Reopen(staff, first.OrderCode));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Qr());
        var replacement = await Reopen(staff, hold.OrderCode);
        Assert.Equal("PENDING", replacement.Status);
        Assert.NotEqual(first.OrderCode, replacement.OrderCode);
        Assert.Equal(replacement.OrderCode, (await Reopen(staff)).OrderCode);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Cash("CASH"));
        gateway.Pay(replacement.OrderCode);
        Assert.Equal("PAID", (await Reopen(staff)).Status);
        await CheckPaid();
    }

    [Fact]
    public async Task Reopening_cancelled_balance_reissues_only_after_amount_verification()
    {
        await Deposit();
        var old = await Qr();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.BalanceAsync(booking, null, staff, "PREPARE_CASH", 1));
        Assert.Equal("PENDING", gateway.State[old.OrderCode].Status);
        gateway.State[old.OrderCode] = gateway.State[old.OrderCode] with { Status = "EXPIRED" };
        var fresh = await Qr();
        Assert.NotEqual(old.OrderCode, fresh.OrderCode);
        Assert.Equal(350000, fresh.Amount);
        Assert.Equal(fresh.OrderCode, (await Qr()).OrderCode);
    }

    [Fact]
    public async Task Closed_browser_and_paid_qr_beat_cash()
    {
        await Deposit();
        gateway.Pay((await Qr()).OrderCode);
        Assert.Equal("PAID", (await Cash()).Status);
        Assert.False(await Payments.Find(x => x.PaymentMethod == "CASH").AnyAsync());
        await CheckPaid();
    }

    [Fact]
    public async Task Balance_expiry_rechecks_provider_without_releasing_booking()
    {
        await Deposit();
        var first = await Qr();
        await Orders.UpdateOneAsync(x => x.OrderCode == first.OrderCode, Builders<PayOsAttempt>.Update.Set(x => x.ExpiresAt, DateTime.UtcNow.AddSeconds(-1)));
        var next = await Qr();
        Assert.Equal("CANCELLED", gateway.State[first.OrderCode].Status);
        Assert.NotEqual(first.OrderCode, next.OrderCode);
        gateway.Pay(next.OrderCode);
        await service.ReconcileAsync();
        await CheckPaid();
    }

    [Fact]
    public async Task Snapshot_survives_changes_and_full_has_no_surcharge()
    {
        var response = await service.CreateIntentAsync(booking, "PAYOS_FULL", client);
        Assert.Equal(500000m, response.Amount);
        Assert.False(await schedule.ReleaseReservationAsync(booking));
        await Sessions.UpdateOneAsync(x => true, Builders<CalendarSession>.Update.Set(s => s.DropInPrice, 800000));
        gateway.Pay(response.Link!.OrderCode);
        await service.ReconcileAsync();
        await CheckPaid();
        var invoice = await Bills.Find(_ => true).SingleAsync();
        await invoices.RefundInvoiceAsync(invoice.Id!, 500000m, "BANK_TRANSFER", "manual");
        Assert.Equal(0m, (await Payments.Find(_ => true).ToListAsync()).Sum(x => x.AmountPaid));
        Assert.Equal("REFUNDED", (await Bills.Find(_ => true).SingleAsync()).Status);
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("amount")]
    [InlineData("session")]
    [InlineData("released")]
    public async Task Invalid_or_late_booking_is_reviewed_without_fulfilment(string reason)
    {
        var id = (await service.CreateIntentAsync(booking, "PAYOS_FULL", client)).Link!.OrderCode;
        if (reason == "expired") await Orders.UpdateOneAsync(x => true, Builders<PayOsAttempt>.Update.Set(x => x.ExpiresAt, DateTime.UtcNow.AddDays(-1)));
        if (reason == "session") await Sessions.UpdateOneAsync(x => true, Builders<CalendarSession>.Update.Set(s => s.Status, "CANCELLED"));
        if (reason == "released") await Bookings.UpdateOneAsync(x => true, Builders<Attendance>.Update.Set(a => a.Status, "CANCELLED"));
        Assert.True(await service.WebhookAsync(gateway.Pay(id, reason == "amount" ? 499999 : null)));
        Assert.True(await Reviews.Find(_ => true).AnyAsync());
        Assert.False(await Bills.Find(_ => true).AnyAsync());
        Assert.False(await Bookings.Find(x => x.Status == "BOOKED").AnyAsync());
    }

    [Fact]
    public async Task Package_duplicate_webhooks_provision_once_with_original_terms()
    {
        var product = new Product { Id = Id(), Type = "PACKAGE", Credits = 8, BasePrice = 2000000, ValidityDays = 30 };
        await Rows<Product>("Products").InsertOneAsync(product);
        var order = await service.PackageAsync(product, client);
        Assert.Equal(2000000, order.Amount);
        Assert.Equal(order.OrderCode, (await service.PackageAsync(product, client)).OrderCode);
        await Rows<Product>("Products").UpdateOneAsync(x => true, Builders<Product>.Update.Set(x => x.Credits, 10));
        Assert.False(await Bills.Find(_ => true).AnyAsync());
        var receipt = gateway.Pay(order.OrderCode);
        await Task.WhenAll(service.WebhookAsync(receipt), service.WebhookAsync(receipt), service.ReconcileAsync());
        await service.WebhookAsync(gateway.Pay(order.OrderCode));
        Assert.Equal(8, (await Rows<ClientPackage>("ClientPackages").Find(x => true).SingleAsync()).CreditsRemaining);
        Assert.Equal("PAID", (await Bills.Find(_ => true).SingleAsync()).Status);
        Assert.Equal(1, await Payments.CountDocumentsAsync(x => true));
        Assert.Equal(1, await Reviews.CountDocumentsAsync(x => true));
    }

    [Fact]
    public async Task Ownership_and_switches_fail_closed_but_studio_remains_available()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CreateIntentAsync(booking, "PAYOS_DEPOSIT", Id()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateIntentAsync(booking, "STRIPE_FULL", client));
        gateway.Enabled = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateIntentAsync(booking, "PAYOS_FULL", client));
        var offline = await service.CreateIntentAsync(booking, "PAY_AT_STUDIO", client);
        Assert.Equal(0, offline.Amount);
        Assert.Equal(500000, offline.AmountDueAtStudio);
        Assert.False(await Bills.Find(x => true).AnyAsync());
    }

    [Fact]
    public async Task Pending_balance_locks_refund_and_rescheduling_and_posts_only_after_verification()
    {
        await Deposit();
        var qr = await Qr();
        var invoice = await Bills.Find(_ => true).SingleAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => invoices.VoidInvoiceAsync(invoice.Id!, "late"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => invoices.RefundInvoiceAsync(invoice.Id!, 1, "CASH", "late"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => schedule.AdminRescheduleBookingAsync(booking, Id()));
        Assert.Equal("PENDING", await service.StatusAsync(qr.OrderCode, gateway.State[qr.OrderCode].LinkId));
        Assert.Null(await service.StatusAsync(qr.OrderCode, "forged"));
        Assert.Equal(1, await Payments.CountDocumentsAsync(x => true));
    }

    [Fact]
    public async Task Rescheduling_moves_existing_invoice_once_and_cancelled_bookings_cannot_be_collected()
    {
        await Deposit();
        var original = await Bills.Find(_ => true).SingleAsync();
        var customerBookings = new CustomerBookingService(db.Database, new BookingInvoices(db.Database, new InvoicePayments(db.Database, new FinanceInvoices(db.Database))),
            new BookingPayments(db.Database), new RescheduleHistory(db.Database),
            new NoOpEmailService(), AccountingFixtureServices.Settings(db), new NoOpWalletService(), null!,
            new BookingNotifications(new NoOpNotificationPublisher()));
        await Rows<CustomerAccount>("CustomerAccounts").InsertOneAsync(new CustomerAccount { ClientId = client });
        var target = Id();
        await Sessions.InsertOneAsync(new CalendarSession { Id = target, Capacity = 2, StartTime = DateTime.UtcNow.AddDays(2) });
        await customerBookings.RescheduleBookingAsync(client, booking, target);
        var invoice = await Bills.Find(_ => true).SingleAsync();
        Assert.Equal(original.Id, invoice.Id);
        Assert.Equal(target, invoice.Lines.Single().CalendarSessionId);
        var moved = invoice.Lines.Single().AttendanceId!;
        Assert.NotEqual(booking, moved);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Qr());
        await customerBookings.CancelBookingAsync(client, moved);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.BalanceAsync(moved, client, null, "QR", null));
        Assert.Equal(0, (await Sessions.Find(x => x.Id == target).SingleAsync()).CurrentBookings);
        Assert.Equal(1, await Payments.CountDocumentsAsync(x => true));
    }

    [Fact]
    public async Task Guest_checkout_requires_the_reservation_token_and_never_spends_member_credits()
    {
        const string guestToken = "example-random-token";
        await Bookings.UpdateOneAsync(x => true, Builders<Attendance>.Update.Set(x => x.GuestCheckoutToken, guestToken));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CreateIntentAsync(booking, "PAYOS_FULL", null, guestToken));
        await Settings.UpdateOneAsync(x => true, Builders<GlobalSettings>.Update.Set(x => x.AllowGuestCheckout, true));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CreateIntentAsync(booking, "PACKAGE_CREDIT", null, guestToken));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CreateIntentAsync(booking, "PAYOS_FULL", null, "wrong"));
        var response = await service.CreateIntentAsync(booking, "PAYOS_FULL", null, guestToken);
        await service.WebhookAsync(gateway.Pay(response.Link!.OrderCode));
        await CheckPaid();
    }

    [Fact]
    public async Task Paid_after_cancellation_before_cash_confirmation_blocks_cash()
    {
        await Deposit();
        var qr = await Qr();
        Assert.Equal("CASH_READY", (await Cash()).Status);
        await service.WebhookAsync(gateway.Pay(qr.OrderCode));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Cash("CASH"));
        Assert.False(await Payments.Find(p => p.PaymentMethod == "CASH").AnyAsync());
        Assert.Equal(1, await Reviews.CountDocumentsAsync(x => true));
    }
}
