using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using SoulPilates.Core.Configuration;
using SoulPilates.Core.Entities;
using SoulPilates.Core.Interfaces;
using SoulPilates.Infrastructure.Data;
using Microsoft.Extensions.Options;

namespace SoulPilates.Services;

/// <summary>
/// Manages the <c>PushSubscriptions</c> Mongo collection and hands payloads
/// off to <see cref="PushDispatcherService"/> via an in-process channel.
///
/// <para>Why a channel and not "just await SendAsync inline"?</para>
/// Sending a push payload is a network call to FCM/APNs/Mozilla. We don't
/// want the booking POST to block on that — the user sees nothing useful
/// from a "delivery confirmed" round-trip and a transient hiccup against
/// FCM shouldn't fail the booking. The channel decouples the two and gives
/// us natural retry headroom.
/// </summary>
public class PushService : IPushService
{
    private readonly IMongoCollection<PushSubscription> _subs;
    private readonly WebPushSettings _settings;
    private readonly Channel<PushJob> _outbox;
    private readonly ILogger<PushService> _logger;

    public PushService(
        MongoDbContext dbContext,
        IOptions<WebPushSettings> settings,
        Channel<PushJob> outbox,
        ILogger<PushService> logger)
    {
        _subs = dbContext.GetCollection<PushSubscription>("PushSubscriptions");
        _settings = settings.Value;
        _outbox = outbox;
        _logger = logger;

        // Best-effort index ensure. The Mongo driver caches the result so
        // this is effectively a no-op after the first call. Failures (e.g.
        // index already exists with different opts) log but don't crash —
        // the collection still works fine without these.
        try
        {
            _subs.Indexes.CreateOne(new CreateIndexModel<PushSubscription>(
                Builders<PushSubscription>.IndexKeys.Ascending(s => s.UserId)));
            _subs.Indexes.CreateOne(new CreateIndexModel<PushSubscription>(
                Builders<PushSubscription>.IndexKeys.Ascending(s => s.EndpointHash),
                new CreateIndexOptions { Unique = true }));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not ensure PushSubscriptions indexes");
        }
    }

    public string GetVapidPublicKey() => _settings.PublicKey;

    public async Task<PushSubscription> SubscribeAsync(string userId, SubscribePushRequest request, string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(request.Endpoint))
            throw new ArgumentException("Endpoint is required.", nameof(request));
        if (request.Keys is null || string.IsNullOrWhiteSpace(request.Keys.P256dh) || string.IsNullOrWhiteSpace(request.Keys.Auth))
            throw new ArgumentException("Keys.p256dh and keys.auth are required.", nameof(request));

        var hash = HashEndpoint(request.Endpoint);

        // Atomic upsert keyed by EndpointHash. Same browser × same user
        // re-subscribing (e.g. after a permission reset) refreshes the
        // Keys + UserAgent rather than spawning duplicate rows.
        // Using ReplaceOneAsync with IsUpsert avoids the race condition
        // where a Find-then-Insert can hit a DuplicateKey error when two
        // concurrent requests both pass the Find check.
        var sub = new PushSubscription
        {
            // Pre-generate an ObjectId so MongoDB never inserts _id:null.
            // On upsert-update this is ignored (existing doc keeps its _id).
            Id = MongoDB.Bson.ObjectId.GenerateNewId().ToString(),
            UserId = userId,
            Endpoint = request.Endpoint,
            EndpointHash = hash,
            P256dh = request.Keys.P256dh,
            Auth = request.Keys.Auth,
            UserAgent = userAgent,
            ConsecutiveFailures = 0,
        };

        var result = await _subs.ReplaceOneAsync(
            s => s.EndpointHash == hash,
            sub,
            new ReplaceOptions { IsUpsert = true });

        // If we updated an existing doc, preserve its original Id
        if (result.UpsertedId is not null)
            sub.Id = result.UpsertedId.ToString()!;

        return sub;
    }

    public async Task UnsubscribeAsync(string userId, string endpoint)
    {
        var hash = HashEndpoint(endpoint);
        await _subs.DeleteOneAsync(s => s.UserId == userId && s.EndpointHash == hash);
    }

    public async Task<IReadOnlyList<PushSubscription>> ListMyDevicesAsync(string userId)
    {
        return await _subs.Find(s => s.UserId == userId).ToListAsync();
    }

    public async Task<int> EnqueueAsync(string userId, PushPayload payload)
    {
        // If the operator hasn't configured VAPID, silently skip — the email
        // fallback path in NotificationPublisher will pick up the slack.
        if (!_settings.Enabled || string.IsNullOrWhiteSpace(_settings.PublicKey))
            return 0;

        var subs = await _subs.Find(s => s.UserId == userId).ToListAsync();
        if (subs.Count == 0) return 0;

        foreach (var sub in subs)
        {
            // Channel.Writer.WriteAsync would await if the channel is bounded
            // and full. We use an unbounded channel (see Program.cs) because
            // the volume is small and we'd rather use a touch of memory than
            // block a booking POST waiting on FCM.
            await _outbox.Writer.WriteAsync(new PushJob(sub, payload));
        }
        return subs.Count;
    }

    // ── Helpers ─────────────────────────────────────────────────────────

    private static string HashEndpoint(string endpoint)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(endpoint));
        return Convert.ToHexString(bytes);
    }
}

/// <summary>One queued delivery: which subscription + what to send.</summary>
public record PushJob(PushSubscription Subscription, PushPayload Payload);
