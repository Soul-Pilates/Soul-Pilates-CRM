namespace SoulPilates.Modules.Payments.Contracts;

/// <summary>
/// Outcome of a Stripe webhook delivery, mapped 1:1 to controller-level HTTP status codes.
/// </summary>
public enum WebhookOutcome
{
    /// <summary>Stripe payments are not enabled on this server (<c>StripeSettings.Enabled = false</c>) — controller returns <c>503</c>.</summary>
    Disabled,

    /// <summary>Signature header missing or did not match <c>WebhookSecret</c> — controller returns <c>400</c>.</summary>
    BadSignature,

    /// <summary>Event id was already processed; side effects skipped — controller returns <c>200</c>.</summary>
    Replayed,

    /// <summary>First-time processing; side effects applied; ledger row written — controller returns <c>200</c>.</summary>
    Processed,

    /// <summary>Event signature verified, but event type is not handled by this server — controller returns <c>200</c> per Stripe's docs.</summary>
    UnsupportedEvent
}
