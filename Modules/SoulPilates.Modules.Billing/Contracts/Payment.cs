using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System;

namespace SoulPilates.Modules.Billing.Contracts;

public class Payment : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string InvoiceId { get; set; } = null!;

    // Set exclusively by the verified settlement service. Never accepted in POS request DTOs.
    public string? SettlementReference { get; set; }
    // Only for an exact offset of a mistaken studio cash balance, never an actual refund.
    public string? ReversesPaymentId { get; set; }
    public string? ReversalReason { get; set; }
    public DateTime PaymentDate { get; set; } = DateTime.UtcNow;
    public decimal AmountPaid { get; set; }
    public string PaymentMethod { get; set; } = "CASH"; // "CASH", "CARD", "BANK_TRANSFER", "STRIPE", "MOMO", "ZALO_PAY"

    [BsonRepresentation(BsonType.ObjectId)]
    public string? LoggedByUserId { get; set; }
}
