using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Modules.Payments.Contracts;
using SoulPilates.SharedKernel;

namespace SoulPilates.Modules.Payments.Application;

internal sealed class Reconciliation(IMongoDatabase db, SePaySettings settings, IHttpClientFactory clients,
    IAuditLogger audit) : IReconciliation
{
    private readonly IMongoCollection<PaymentReview> reviews = db.GetCollection<PaymentReview>("PaymentReviews");
    private readonly IMongoCollection<PayOsAttempt> orders = db.GetCollection<PayOsAttempt>("PayOsAttempts");
    private readonly IMongoCollection<BsonDocument> events = db.GetCollection<BsonDocument>("SePayEvents");
    private readonly IMongoCollection<Payment> ledger = db.GetCollection<Payment>("Payments");

    public async Task<ReviewPage> ListAsync(bool resolved, string? search, int page, CancellationToken ct)
    {
        var f = Builders<PaymentReview>.Filter;
        var filter = f.Eq(x => x.Provider, "SEPAY") &
            (resolved ? f.Ne(x => x.ResolvedAt, null) : f.Eq(x => x.ResolvedAt, null));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = new BsonRegularExpression(Regex.Escape(search.Trim()), "i");
            filter &= f.Regex(x => x.Code, term) | f.Regex(x => x.Reference, term) |
                f.Regex(x => x.BankReference, term) | f.Regex(x => x.InvoiceId, term) | f.Regex(x => x.Reason, term);
        }
        var rows = await reviews.Find(filter).SortByDescending(x => x.CreatedAt).ThenBy(x => x.Id)
            .Skip((page - 1) * 25).Limit(25).ToListAsync(ct);
        return new(rows, await reviews.CountDocumentsAsync(filter, cancellationToken: ct), page);
    }

    public async Task<bool> DecideAsync(ReviewDecision decision, string actor, CancellationToken ct)
    {
        var note = decision.Note.Trim();
        var result = await reviews.UpdateOneAsync(x => x.Id == decision.Id && x.Provider == "SEPAY" &&
            (decision.Resolve ? x.ResolvedAt == null : x.ResolvedAt != null),
            Builders<PaymentReview>.Update.Set(x => x.ResolvedAt, decision.Resolve ? DateTime.UtcNow : (DateTime?)null)
                .Set(x => x.Resolution, note).Set(x => x.ResolvedBy, actor), cancellationToken: ct);
        if (result.ModifiedCount != 1) return false;
        await audit.LogAsync(decision.Resolve ? "RESOLVE" : "REOPEN", "PaymentReview", decision.Id,
            after: new { note, actor }, ct: ct);
        return true;
    }

    // API UUIDs differ from numeric webhook IDs. This comparison never books money.
    public async Task<SyncResult?> SyncAsync(bool scheduled, CancellationToken ct)
    {
        var connection = await settings.ConnectionAsync(scheduled);
        if (connection == null) return null;
        await using var gate = await PaymentLock.TakeAsync(db, "sepay:reconciliation");
        var now = DateTime.UtcNow;
        var until = StudioTime.Local(now).AddMinutes(scheduled ? -2 : 0);
        static string Time(DateTime time) => Uri.EscapeDataString(time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        var host = connection.Sandbox ? "https://userapi-sandbox.sepay.vn" : "https://userapi.sepay.vn";
        var url = $"{host}/v2/transactions?bank_account_id={connection.AccountId}&transfer_type=in" +
            $"&transaction_date_from={Time(until.AddDays(-1))}&transaction_date_to={Time(until)}&per_page=100&transaction_date_sort=asc";
        using var http = clients.CreateClient("sepay-reconciliation");
        var seen = new HashSet<Guid>();
        var matchedOrders = new HashSet<string>();
        var matched = 0;
        for (var page = 1; ; page++)
        {
            if (page > 100) throw new InvalidDataException();
            using var request = new HttpRequestMessage(HttpMethod.Get, url + "&page=" + page);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", connection.Token);
            using var response = await http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            using var body = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
            var root = body.RootElement;
            if (root.GetProperty("status").GetString() != "success") throw new InvalidDataException();
            foreach (var item in root.GetProperty("data").EnumerateArray())
            {
                if (!string.Equals(item.GetProperty("bank_account_id").GetString(), connection.AccountId, StringComparison.OrdinalIgnoreCase)
                    || item.GetProperty("account_number").GetString() != connection.Account) throw new InvalidDataException();
                if (item.GetProperty("amount_in").GetDecimal() <= 0) continue;
                var id = item.GetProperty("id").GetGuid();
                if (seen.Add(id) && await CompareAsync(id, item, connection, matchedOrders, ct)) matched++;
            }
            if (!root.GetProperty("meta").GetProperty("pagination").GetProperty("has_more").GetBoolean()) break;
            await Task.Delay(1000, ct);
        }
        return new(seen.Count, matched, seen.Count - matched, now);
    }

    private async Task<bool> CompareAsync(Guid id, JsonElement item, SePaySettings.Connection connection, HashSet<string> matchedOrders, CancellationToken ct)
    {
        var code = item.GetProperty("code").GetString()?.ToUpperInvariant();
        var reference = item.GetProperty("reference_number").GetString();
        var amount = item.GetProperty("amount_in").GetDecimal();
        PayOsAttempt? order = null;
        // Old QR codes with six-letter prefixes remain searchable for reconciliation.
        if (code != null && Regex.IsMatch(code, @"\A[A-Z]{2,6}[1-9][0-9]{12}\z"))
        {
            var number = long.Parse(code[^13..], CultureInfo.InvariantCulture);
            order = await orders.Find(x => x.OrderCode == number && x.Provider == "SEPAY" &&
                x.Qr != null && x.Qr.Description == code).FirstOrDefaultAsync(ct);
        }
        var reason = "UNMATCHED";
        if (order != null)
        {
            if (order.Qr?.AccountNumber != connection.Account || order.Qr.Bin != connection.Bin) reason = "WRONG_RECIPIENT_OR_DIRECTION";
            else if (order.Amount != amount) reason = "AMOUNT_MISMATCH";
            else if (order.Status != "PAID") reason = "PAYMENT_NOT_CONFIRMED";
            else if (string.IsNullOrWhiteSpace(reference) || string.IsNullOrEmpty(order.Reference)) reason = "MISSING_REFERENCE";
            else
            {
                var f = Builders<BsonDocument>.Filter;
                var confirmed = await events.Find(f.Eq("_id", order.Reference) & f.Eq("Success", true) &
                    f.Eq("OrderCode", order.OrderCode) & f.Eq("ReferenceCode", reference) & f.Eq("Amount", amount)).AnyAsync(ct);
                if (confirmed && await ledger.Find(x => x.InvoiceId == order.InvoiceId && x.Id == order.PaymentId &&
                    x.SettlementReference == "SEPAY:" + order.Reference && x.AmountPaid == amount).AnyAsync(ct) &&
                    matchedOrders.Add(order.PaymentId)) return true;
                reason = "LEDGER_MISMATCH";
            }
        }
        // Reuse an exception already raised by a webhook only with corroborating fields.
        if (order != null && !string.IsNullOrWhiteSpace(reference) &&
            await reviews.Find(r => r.Provider == "SEPAY" && r.InvoiceId == order.InvoiceId &&
                r.BankReference == reference && r.Code == code && r.Amount == amount &&
                r.Id.StartsWith("sepay:")).AnyAsync(ct)) return false;

        var key = "api:" + id;
        var u = Builders<PaymentReview>.Update;
        await reviews.UpdateOneAsync(x => x.Id == key, u.SetOnInsert(x => x.Provider, "SEPAY")
            .SetOnInsert(x => x.Reference, id.ToString()).SetOnInsert(x => x.BankReference, reference)
            .SetOnInsert(x => x.Code, code).SetOnInsert(x => x.Amount, amount).SetOnInsert(x => x.Expected, order?.Amount)
            .SetOnInsert(x => x.InvoiceId, order?.InvoiceId).SetOnInsert(x => x.Reason, reason)
            .SetOnInsert(x => x.CreatedAt, DateTime.UtcNow), new UpdateOptions { IsUpsert = true }, ct);
        return false;
    }
}

internal sealed class ReconciliationWorker(IServiceScopeFactory scopes, ILogger<ReconciliationWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<IReconciliation>().SyncAsync(true, stoppingToken);
                if (result != null) log.LogInformation("SePay reconciliation: {Scanned} checked, {Flagged} flagged", result.Scanned, result.Flagged);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { log.LogWarning("SePay reconciliation failed: {Failure}", ex.GetType().Name); }
        }
    }
}
