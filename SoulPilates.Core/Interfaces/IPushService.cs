using SoulPilates.Core.Entities;

namespace SoulPilates.Core.Interfaces;

/// <summary>
/// Manages push subscriptions and enqueues outbound payloads. The actual
/// HTTP delivery happens asynchronously in <c>PushDispatcherService</c> so
/// publishing a notification never blocks the request thread.
/// </summary>
public interface IPushService
{
    /// <summary>Register or refresh a subscription for the given user.</summary>
    Task<PushSubscription> SubscribeAsync(string userId, SubscribePushRequest request, string? userAgent);

    /// <summary>Remove a subscription by endpoint (idempotent).</summary>
    Task UnsubscribeAsync(string userId, string endpoint);

    /// <summary>List a user's registered devices for the settings UI.</summary>
    Task<IReadOnlyList<PushSubscription>> ListMyDevicesAsync(string userId);

    /// <summary>
    /// Enqueue a payload for every subscription belonging to <paramref name="userId"/>.
    /// Returns the number of subscriptions targeted — zero if the user has
    /// none registered, which is the publisher's signal to fall back to email.
    /// </summary>
    Task<int> EnqueueAsync(string userId, PushPayload payload);

    /// <summary>Returns the configured VAPID public key (base64url).</summary>
    string GetVapidPublicKey();
}

/// <summary>Subscribe-request DTO matching the W3C PushSubscription.toJSON shape.</summary>
public class SubscribePushRequest
{
    public string Endpoint { get; set; } = null!;
    public SubscribeKeys Keys { get; set; } = null!;
}

public class SubscribeKeys
{
    public string P256dh { get; set; } = null!;
    public string Auth { get; set; } = null!;
}

/// <summary>
/// The shape the service worker receives. Mirrors the Notification API plus a
/// <c>url</c> field the click handler navigates to.
/// </summary>
public class PushPayload
{
    public string Title { get; set; } = "Soul Pilates";
    public string Body { get; set; } = string.Empty;
    public string? Icon { get; set; }
    public string? Badge { get; set; }
    /// <summary>Where the click handler navigates. Defaults to <c>/admin/</c>.</summary>
    public string? Url { get; set; }
    /// <summary>Collapse tag — duplicate pings with the same tag replace each other.</summary>
    public string? Tag { get; set; }
}
