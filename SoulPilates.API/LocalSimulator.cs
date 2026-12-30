#if PAYOS_SIMULATOR
using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using SoulPilates.Services;

// This file is excluded from ordinary builds. The bank state is independent of the
// CRM ledger so retries, webhook delivery and polling exercise the settlement code.
internal sealed class LocalSimulator(MongoDbContext db) : IPayOsGateway
{
    private const string ReturnUrl = "http://localhost:4322/payment-result/";
    private const string Origin = "http://localhost:5081";
    private sealed class Transfer
    {
        public long Id { get; set; }
        public string Link { get; set; } = Guid.NewGuid().ToString("N");
        public decimal Amount { get; set; }
        public DateTime Expires { get; set; }
        public string Status { get; set; } = "PENDING";
        public string Reference => "DEMO-" + Link;
    }
    private readonly IMongoCollection<Transfer> bank = db.GetCollection<Transfer>("SimulatedTransfers");
    private readonly string deliveryToken = Guid.NewGuid().ToString("N");

    public static void Register(WebApplicationBuilder builder)
    {
        if (!builder.Environment.IsEnvironment("LocalSimulator") ||
            builder.Configuration["MongoDbSettings:DatabaseName"] != "soulpilates_simulator" ||
            builder.Configuration["MongoDbSettings:ConnectionString"] != "mongodb://mongo:27017")
            throw new InvalidOperationException("Simulator requires the dedicated local Compose project.");
        builder.Services.AddSingleton<LocalSimulator>();
        builder.Services.AddSingleton<IPayOsGateway>(sp => sp.GetRequiredService<LocalSimulator>());
    }

    public Task<PayOsStatus> StatusAsync() => Task.FromResult(new PayOsStatus(true, true, ReturnUrl));
    public Task<PayOsStatus> ConfigureAsync(PayOsOptions options) => throw new ArgumentException("Simulation only");

    public async Task<PayOsResult> CreateAsync(PayOsAttempt order)
    {
        var row = new Transfer { Id = order.OrderCode, Amount = order.Amount, Expires = order.ExpiresAt };
        await bank.InsertOneAsync(row);
        return new(row.Id, row.Link, row.Amount, row.Status, 0, CheckoutUrl: Origin + "/simulation/" + row.Link);
    }

    public async Task<PayOsResult> LookupAsync(long id, bool cancel = false)
    {
        if (cancel) await bank.UpdateOneAsync(x => x.Id == id && x.Status == "PENDING",
            Builders<Transfer>.Update.Set(x => x.Status, "CANCELLED"));
        var row = await bank.Find(x => x.Id == id).SingleAsync();
        var paid = row.Status == "PAID";
        return new(id, row.Link, row.Amount, row.Status, paid ? row.Amount : 0, paid ? row.Reference : null);
    }

    public async Task<PayOsReceipt?> VerifyAsync(JsonElement payload)
    {
        // Only the in-process simulator can deliver events, never arbitrary HTTP JSON.
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("token", out var token) ||
            token.ValueKind != JsonValueKind.String || token.GetString() != deliveryToken) return null;
        var id = payload.GetProperty("id").GetInt64();
        var row = await bank.Find(x => x.Id == id && x.Status == "PAID").SingleAsync();
        return new(id, row.Link, row.Amount, row.Reference);
    }

    public static async Task MapAsync(WebApplication app)
    {
        var gateway = app.Services.GetRequiredService<LocalSimulator>();
        await gateway.SeedAsync(app.Configuration["AdminSeed:Password"]!);
        app.MapGet("/simulation/{link}", gateway.ShowAsync);
        app.MapPost("/simulation/{link}", gateway.SubmitAsync);
    }

    private async Task<IResult> ShowAsync(string link, HttpContext context)
    {
        var row = await bank.Find(x => x.Link == link).FirstOrDefaultAsync();
        if (row == null) return Results.NotFound();
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "same-origin";
        context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'";
        return Results.Content($$"""
            <!doctype html><html lang="vi"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>Thử thanh toán · Soul Pilates</title>
            <style>
            body{font:16px/1.5 system-ui;background:#f5f3ed;color:#233f36;margin:0}
            main{max-width:420px;margin:5vh auto;background:white;padding:30px;border-radius:20px}
            strong{color:#984710}h1{margin:14px 0 0}form{display:grid;gap:10px;margin-top:28px}
            button{border:1px solid #c3d2c8;border-radius:12px;background:white;color:inherit;padding:14px;font:inherit;cursor:pointer}
            button:first-child,button:hover{background:#234c3b;color:white}
            </style><main><strong>GIẢ LẬP · Không chuyển tiền thật</strong>
            <h1>{{row.Amount.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN"))}} ₫</h1>
            Đơn {{row.Id}} · {{row.Status}}
            <form method="post">
            <button name="action" value="pay">Thanh toán thành công</button>
            <button name="action" value="repeat">Gửi hai thông báo cho cùng khoản thu</button>
            <button name="action" value="poll">Đã trả, chờ hệ thống tự tra cứu</button>
            <button name="action" value="fail">Thanh toán thất bại</button>
            <button name="action" value="expire">Mã QR hết hạn</button>
            </form></main></html>
            """, "text/html; charset=utf-8");
    }

    private async Task<IResult> SubmitAsync(string link, HttpContext context, IPayOsService service)
    {
        if (context.Request.Headers.Origin != Origin || !context.Request.HasFormContentType)
            return Results.BadRequest();
        var action = (await context.Request.ReadFormAsync())["action"].ToString();
        var status = action switch {
            "pay" or "repeat" or "poll" => "PAID",
            "fail" => "CANCELLED", "expire" => "EXPIRED", _ => null
        };
        if (status == null) return Results.BadRequest();
        var row = await bank.FindOneAndUpdateAsync(x => x.Link == link && x.Status == "PENDING" && x.Expires > DateTime.UtcNow,
            Builders<Transfer>.Update.Set(x => x.Status, status));
        if (row == null) return Results.Conflict("Mã đã đóng hoặc quá hạn. Vui lòng kiểm tra lại hóa đơn.");
        if (action is "pay" or "repeat")
        {
            var evt = JsonSerializer.SerializeToElement(new { token = deliveryToken, id = row.Id });
            await service.WebhookAsync(evt);
            if (action == "repeat") await service.WebhookAsync(evt);
        }
        else if (action != "poll") await service.ReconcileAsync();
        return Results.Redirect($"{ReturnUrl}?orderCode={row.Id}&id={link}");
    }

    private async Task SeedAsync(string password)
    {
        const string email = "guest@studio.test";
        const string client = "1234567890abcdef12345678";
        var customers = db.GetCollection<CustomerAccount>("CustomerAccounts");
        var clients = db.GetCollection<Client>("Clients");
        if (!await clients.Find(x => x.Id == client).AnyAsync())
            await clients.InsertOneAsync(new Client { Id = client, Email = email, FullName = "Demo Guest", PhoneNumber = "0900000001" });
        if (!await customers.Find(x => x.Email == email).AnyAsync())
            await customers.InsertOneAsync(new CustomerAccount { ClientId = client, Email = email, FullName = "Demo Guest",
                EmailVerified = true, PhoneNumber = "0900000001", OnboardingCompleted = true, PasswordHash = PasswordHasher.Hash(password) });
        var products = db.GetCollection<Product>("Products");
        if (!await products.Find(x => x.Type == "PACKAGE" && x.IsActive).AnyAsync())
            await products.InsertOneAsync(new Product { Name = "Demo · 5 buổi", Type = "PACKAGE", FormatRestriction = "GROUP",
                IsFeatured = true, Credits = 5, BasePrice = 2250000, ValidityDays = 30 });
        var sessions = db.GetCollection<CalendarSession>("CalendarSessions");
        for (int i = 1; i <= 7; i++)
        {
            var start = DateTime.UtcNow.AddHours(7).Date.AddDays(i).AddHours(3);
            if (!await sessions.Find(x => x.StartTime == start && x.ClassName == "Demo Pilates").AnyAsync())
                await sessions.InsertOneAsync(new CalendarSession { ClassName = "Demo Pilates", InstructorName = "Demo",
                    Capacity = 12, StartTime = start, EndTime = start.AddHours(1), DropInPrice = 1000000 });
        }
    }
}
#endif
