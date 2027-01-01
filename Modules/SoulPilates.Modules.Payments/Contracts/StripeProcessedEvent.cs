using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System;

namespace SoulPilates.Modules.Payments.Contracts;

/// <summary>
/// Audit + idempotency record for every Stripe webhook event we successfully process.
/// We dedupe on Stripe's <c>EventId</c> (e.g., <c>evt_1Q...</c>) so a replay (which Stripe will do
/// liberally) does not re-fire side effects.
/// </summary>
public class StripeProcessedEvent : BaseEntity
{
    /// <summary>Stripe-assigned event id (<c>evt_xxx</c>) — globally unique.</summary>
    public string EventId { get; set; } = null!;

    /// <summary>e.g. <c>payment_intent.succeeded</c>, <c>payment_intent.payment_failed</c>.</summary>
    public string EventType { get; set; } = null!;

    /// <summary>Server time when we accepted &amp; processed the event.</summary>
    public DateTime ProcessedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Optional Stripe object id surfaced for debugging (typically a payment intent id).</summary>
    public string? RelatedObjectId { get; set; }
}
