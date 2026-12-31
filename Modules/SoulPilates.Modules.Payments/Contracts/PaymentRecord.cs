using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System;

namespace SoulPilates.Modules.Payments.Contracts;

/// <summary>
/// Tracks individual payment transactions for class bookings.
/// Supports Stripe online payments (deposit/full) and studio-collected payments.
/// </summary>
public class PaymentRecord : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string AttendanceId { get; set; } = null!;

    [BsonRepresentation(BsonType.ObjectId)]
    public string? ClientId { get; set; }

    /// <summary>"DEPOSIT", "FULL", "STUDIO_BALANCE"</summary>
    public string PaymentType { get; set; } = "DEPOSIT";

    /// <summary>"STRIPE", "CASH", "BANK_TRANSFER"</summary>
    public string PaymentMethod { get; set; } = "STRIPE";

    public decimal Amount { get; set; }
    public string Currency { get; set; } = "VND";

    /// <summary>"PENDING", "SUCCEEDED", "FAILED", "REFUNDED"</summary>
    public string Status { get; set; } = "PENDING";

    // Stripe references
    public string? StripePaymentIntentId { get; set; }
    public string? StripeChargeId { get; set; }
    // Embedded Checkout: the PaymentIntent doesn't exist until payment, so we key
    // the record by the Checkout Session id and backfill the PaymentIntent on finalise.
    public string? StripeCheckoutSessionId { get; set; }

    public DateTime? PaidAt { get; set; }

    // Refund tracking
    public string? RefundReason { get; set; }
    public DateTime? RefundedAt { get; set; }
}
