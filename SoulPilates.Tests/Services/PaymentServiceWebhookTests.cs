using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Services;
using SoulPilates.Tests.Fixtures;
using System.Text;

namespace SoulPilates.Tests.Services;

/// <summary>
/// Black-box tests for <see cref="PaymentService.HandleWebhookAsync"/>.
/// Run against a real Mongo (Testcontainers) so dedup index + duplicate-key races behave like production.
/// </summary>
public class PaymentServiceWebhookTests : IClassFixture<MongoFixture>, IAsyncLifetime
{
    private readonly MongoFixture _mongo;
    private readonly IMongoCollection<StripeProcessedEvent> _processed;
    private readonly IMongoCollection<PaymentRecord> _payments;

    private const string TestWebhookSecret = "whsec_test_unit_only_secret_DO_NOT_USE_IN_PROD";

    public PaymentServiceWebhookTests(MongoFixture mongo)
    {
        _mongo = mongo;
        _processed = _mongo.Context.GetCollection<StripeProcessedEvent>("StripeProcessedEvents");
        _payments = _mongo.Context.GetCollection<PaymentRecord>("PaymentRecords");
    }

    public async Task InitializeAsync()
    {
        // Each test starts on a clean slate. Cheaper than spinning up a fresh DB per test.
        await _processed.DeleteManyAsync(Builders<StripeProcessedEvent>.Filter.Empty);
        await _payments.DeleteManyAsync(Builders<PaymentRecord>.Filter.Empty);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private PaymentService BuildService(bool enabled, string secretKey = "", string webhookSecret = "") =>
        AccountingFixtureServices.Payments(
            _mongo.Context,
            new StubSettingsService(enabled, secretKey, webhookSecret),
            NullLogger<PaymentService>.Instance,
            new SoulPilates.Tests.TestHelpers.NoOpAuditLogger(),
            new SoulPilates.Tests.TestHelpers.NoOpNotificationPublisher(),
            new SoulPilates.Tests.TestHelpers.NoOpInvoiceService(),
            new SoulPilates.Tests.TestHelpers.NoOpWalletService(),
            new SoulPilates.Tests.TestHelpers.NoOpEmailService());

    /// <summary>
    /// Minimal <see cref="ISettingsService"/> double for the webhook tests. The
    /// webhook paths under test do not touch deposit % or online-fee % — only
    /// <see cref="PaymentService.QuotePriceAsync"/> does — so a defaults-shaped
    /// <see cref="GlobalSettings"/> is enough to satisfy the constructor and any
    /// incidental lookups.
    /// </summary>
    private sealed class StubSettingsService : ISettingsService
    {
        private readonly StripeConfigResult _stripeConfig;

        public StubSettingsService(bool enabled = false, string secretKey = "", string webhookSecret = "")
        {
            _stripeConfig = new StripeConfigResult
            {
                Enabled = enabled,
                SecretKey = secretKey,
                WebhookSecret = webhookSecret,
            };
        }

        public Task<GlobalSettings> GetAsync(CancellationToken ct = default)
            => Task.FromResult(new GlobalSettings());
        public Task<GlobalSettings> UpdateAsync(GlobalSettings update, CancellationToken ct = default)
            => Task.FromResult(update);
        public Task<GlobalSettings> UpdateVipAsync(VipSettingsPatch patch, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GlobalSettings> UpdateOffersAsync(bool enabled, List<PromoOffer> offers, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GlobalSettings> UpdateVoucherConfigAsync(List<VoucherLocation> locations, List<VoucherPromotion> promotions, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GlobalSettings> UpdateRetentionAsync(RetentionSettingsPatch patch, CancellationToken ct = default)
            => Task.FromResult(new GlobalSettings());
        public Task<(decimal MarketingPct, decimal SavingsPct, decimal OwnersPct)> GetEffectiveAllocationAsync(int year, int month, CancellationToken ct = default)
            => Task.FromResult((30m, 20m, 50m));
        public Task<List<MonthlyAllocationOverride>> ListAllocationOverridesAsync(CancellationToken ct = default)
            => Task.FromResult(new List<MonthlyAllocationOverride>());
        public Task<MonthlyAllocationOverride> UpsertAllocationOverrideAsync(MonthlyAllocationOverride payload, CancellationToken ct = default)
            => Task.FromResult(payload);
        public Task DeleteAllocationOverrideAsync(string id, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<CompanyScheduleConfig> GetScheduleConfigAsync(CancellationToken ct = default)
            => Task.FromResult(new CompanyScheduleConfig());
        public Task<CompanyScheduleConfig> UpdateScheduleConfigAsync(CompanyScheduleConfig config, CancellationToken ct = default)
            => Task.FromResult(config);
        public Task<StripeConfigResult> GetDecryptedStripeConfigAsync(CancellationToken ct = default)
            => Task.FromResult(_stripeConfig);
        public Task UpdateStripeKeysAsync(bool enabled, string? publishableKey, string? secretKey, string? webhookSecret, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<int> UpdateMaterialisationHorizonAsync(int horizonDays, CancellationToken ct = default) => Task.FromResult(horizonDays);
        public Task<List<EmailTemplate>> GetEmailTemplatesAsync(CancellationToken ct = default) => Task.FromResult(new List<EmailTemplate>());
        public Task<EmailTemplate?> GetResolvedEmailTemplateAsync(string id, CancellationToken ct = default) => Task.FromResult<EmailTemplate?>(null);
        public Task<EmailTemplate> UpdateEmailTemplateAsync(string id, string subject, string bodyHtml, CancellationToken ct = default) => Task.FromResult(new EmailTemplate());
        public Task<EmailTemplate> SetEmailTemplateEnabledAsync(string id, bool isEnabled, CancellationToken ct = default) => Task.FromResult(new EmailTemplate());
    }

    private PaymentService BuildServiceEnabled() =>
        BuildService(true, "sk_test_dummy", TestWebhookSecret);

    private PaymentService BuildServiceDisabled() =>
        BuildService(false);

    /// <summary>
    /// Build a real Stripe-formatted payload + signature header that <c>EventUtility.ConstructEvent</c>
    /// will accept. Stripe's signature is HMAC-SHA256 over <c>"{timestamp}.{payload}"</c> using the webhook secret.
    /// </summary>
    private static (string Payload, string SignatureHeader) BuildSignedEvent(string eventId, string eventType, string objectId)
    {
        // Stripe.net's EventConverter pivots on event type to deserialise data.object — we emit
        // a shape that matches the inferred type (payment_intent | customer | invoice | charge) so the
        // converter doesn't NRE for unsupported events.
        string dataObject = eventType switch
        {
            "payment_intent.succeeded" => $$"""
            {
              "id": "{{objectId}}",
              "object": "payment_intent",
              "amount": 100000,
              "currency": "vnd",
              "amount_received": 100000,
              "status": "succeeded"
            }
            """,
            "payment_intent.payment_failed" => $$"""
            {
              "id": "{{objectId}}",
              "object": "payment_intent",
              "amount": 100000,
              "currency": "vnd",
              "status": "requires_payment_method"
            }
            """,
            "customer.created" => $$"""
            {
              "id": "{{objectId}}",
              "object": "customer",
              "email": "unit@test.local"
            }
            """,
            _ => $$"""
            {
              "id": "{{objectId}}",
              "object": "unknown"
            }
            """
        };

        var payload = $$"""
        {
          "id": "{{eventId}}",
          "object": "event",
          "type": "{{eventType}}",
          "api_version": "2024-06-20",
          "created": 1700000000,
          "livemode": false,
          "pending_webhooks": 0,
          "request": { "id": null, "idempotency_key": null },
          "data": {
            "object": {{dataObject}}
          }
        }
        """;

        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signedPayload = $"{timestamp}.{payload}";

        using var hmac = new System.Security.Cryptography.HMACSHA256(Encoding.UTF8.GetBytes(TestWebhookSecret));
        var sigBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(signedPayload));
        var sig = Convert.ToHexString(sigBytes).ToLowerInvariant();

        var header = $"t={timestamp},v1={sig}";
        return (payload, header);
    }

    /// <summary>Generate a fresh 24-char ObjectId-compatible hex string for BsonRepresentation fields.</summary>
    private static string NewOid() => MongoDB.Bson.ObjectId.GenerateNewId().ToString();

    [Fact]
    public async Task Disabled_Stripe_returns_Disabled_outcome()
    {
        var svc = BuildServiceDisabled();

        var outcome = await svc.HandleWebhookAsync("any payload", "any sig");

        outcome.Should().Be(WebhookOutcome.Disabled);
    }

    [Fact]
    public async Task Bad_signature_returns_BadSignature_outcome()
    {
        var svc = BuildServiceEnabled();

        var outcome = await svc.HandleWebhookAsync("not even valid json", "t=0,v1=deadbeef");

        outcome.Should().Be(WebhookOutcome.BadSignature);
    }

    [Fact]
    public async Task First_delivery_of_payment_intent_succeeded_returns_Processed_and_writes_dedup_row()
    {
        var svc = BuildService(false, "sk_test_dummy", TestWebhookSecret);

        // A signed receipt may promote only the original live reservation.
        var client = NewOid();
        var attendance = new Attendance { ClientId = client, CalendarSessionId = NewOid(), Status = "RESERVED",
            PaymentMethod = "STRIPE_DEPOSIT", AmountDueAtStudio = 200000, ReservedAt = DateTime.UtcNow };
        await _mongo.Context.GetCollection<Attendance>("Attendances").InsertOneAsync(attendance);
        await _mongo.Context.GetCollection<CalendarSession>("CalendarSessions").InsertOneAsync(new()
        {
            Id = attendance.CalendarSessionId, StartTime = DateTime.UtcNow.AddDays(1),
            Capacity = 1, CurrentBookings = 1, DropInPrice = 300000
        });
        await _payments.InsertOneAsync(new PaymentRecord
        {
            StripePaymentIntentId = "pi_test_123",
            Status = "PENDING",
            AttendanceId = attendance.Id!,
            ClientId = client,
            PaymentType = "DEPOSIT",
            PaymentMethod = "STRIPE",
            Amount = 100000m,
            Currency = "VND"
        });

        var (payload, sig) = BuildSignedEvent("evt_unit_001", "payment_intent.succeeded", "pi_test_123");
        var outcome = await svc.HandleWebhookAsync(payload, sig);

        outcome.Should().Be(WebhookOutcome.Processed);
        (await _processed.CountDocumentsAsync(Builders<StripeProcessedEvent>.Filter.Empty)).Should().Be(1);
        var row = await _processed.Find(Builders<StripeProcessedEvent>.Filter.Empty).FirstOrDefaultAsync();
        row.EventId.Should().Be("evt_unit_001");
        row.EventType.Should().Be("payment_intent.succeeded");
        row.RelatedObjectId.Should().Be("pi_test_123");

        // PaymentRecord side-effect:
        var record = await _payments.Find(p => p.StripePaymentIntentId == "pi_test_123").FirstAsync();
        record.Status.Should().Be("SUCCEEDED");
        record.PaidAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Replay_of_same_event_id_returns_Replayed_and_does_not_re_apply_side_effect()
    {
        var svc = BuildServiceEnabled();

        await _payments.InsertOneAsync(new PaymentRecord
        {
            StripePaymentIntentId = "pi_test_dedup",
            Status = "PENDING",
            AttendanceId = NewOid(),
            ClientId = NewOid(),
            PaymentType = "DEPOSIT",
            PaymentMethod = "STRIPE",
            Amount = 100000m,
            Currency = "VND"
        });

        var (payload, sig) = BuildSignedEvent("evt_unit_002", "payment_intent.succeeded", "pi_test_dedup");

        var first = await svc.HandleWebhookAsync(payload, sig);
        first.Should().Be(WebhookOutcome.Processed);

        var firstPaidAt = (await _payments.Find(p => p.StripePaymentIntentId == "pi_test_dedup").FirstAsync()).PaidAt;
        firstPaidAt.Should().BeNull("unmatched payments must remain unfulfilled");
        (await _mongo.Context.GetCollection<PaymentReview>("PaymentReviews")
            .Find(x => x.Reference == "pi_test_dedup").CountDocumentsAsync()).Should().Be(1);

        // Replay — same payload + same signature, slight pause to ensure timestamp difference would be detected if we didn't dedup.
        await Task.Delay(50);
        var replay = await svc.HandleWebhookAsync(payload, sig);
        replay.Should().Be(WebhookOutcome.Replayed);

        var secondPaidAt = (await _payments.Find(p => p.StripePaymentIntentId == "pi_test_dedup").FirstAsync()).PaidAt;
        secondPaidAt.Should().Be(firstPaidAt, "replay must not change PaidAt — proves no second UpdateOne");

        (await _processed.CountDocumentsAsync(Builders<StripeProcessedEvent>.Filter.Empty)).Should().Be(1);
    }

    [Fact]
    public async Task Payment_intent_payment_failed_marks_FAILED_idempotently()
    {
        var svc = BuildServiceEnabled();

        await _payments.InsertOneAsync(new PaymentRecord
        {
            StripePaymentIntentId = "pi_fail_001",
            Status = "PENDING",
            AttendanceId = NewOid(),
            ClientId = NewOid(),
            PaymentType = "DEPOSIT",
            PaymentMethod = "STRIPE",
            Amount = 50000m,
            Currency = "VND"
        });

        var (payload, sig) = BuildSignedEvent("evt_unit_fail", "payment_intent.payment_failed", "pi_fail_001");

        var first = await svc.HandleWebhookAsync(payload, sig);
        first.Should().Be(WebhookOutcome.Processed);

        var record = await _payments.Find(p => p.StripePaymentIntentId == "pi_fail_001").FirstAsync();
        record.Status.Should().Be("FAILED");

        var replay = await svc.HandleWebhookAsync(payload, sig);
        replay.Should().Be(WebhookOutcome.Replayed);
    }

    [Fact]
    public async Task Unsupported_event_type_returns_UnsupportedEvent_and_does_not_dedup()
    {
        var svc = BuildServiceEnabled();

        var (payload, sig) = BuildSignedEvent("evt_unit_unsupp", "customer.created", "cus_xxx");

        var outcome = await svc.HandleWebhookAsync(payload, sig);

        outcome.Should().Be(WebhookOutcome.UnsupportedEvent);
        // Spec footprint: don't dedupe events we didn't act on, so a future slice handling them isn't blocked.
        (await _processed.CountDocumentsAsync(Builders<StripeProcessedEvent>.Filter.Empty)).Should().Be(0);
    }

    [Fact]
    public async Task Concurrent_deliveries_of_same_event_only_apply_side_effect_once()
    {
        var svc = BuildServiceEnabled();

        await _payments.InsertOneAsync(new PaymentRecord
        {
            StripePaymentIntentId = "pi_race_001",
            Status = "PENDING",
            AttendanceId = NewOid(),
            ClientId = NewOid(),
            PaymentType = "DEPOSIT",
            PaymentMethod = "STRIPE",
            Amount = 75000m,
            Currency = "VND"
        });

        var (payload, sig) = BuildSignedEvent("evt_unit_race", "payment_intent.succeeded", "pi_race_001");

        // Fire 5 concurrent deliveries — the unique index is the safety net even if the AnyAsync() check both pass.
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => svc.HandleWebhookAsync(payload, sig)));

        results.Count(o => o == WebhookOutcome.Processed).Should().Be(1);
        results.Count(o => o == WebhookOutcome.Replayed).Should().Be(4);
        (await _processed.CountDocumentsAsync(Builders<StripeProcessedEvent>.Filter.Empty)).Should().Be(1);
    }
}
