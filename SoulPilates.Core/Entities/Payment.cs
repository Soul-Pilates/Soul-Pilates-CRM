using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using SoulPilates.Core.Entities;
using System;

namespace SoulPilates.Core.Entities;

public class Payment : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string InvoiceId { get; set; } = null!;
    
    public DateTime PaymentDate { get; set; } = DateTime.UtcNow;
    public decimal AmountPaid { get; set; }
    public string PaymentMethod { get; set; } = "CASH"; // "CASH", "CARD", "BANK_TRANSFER", "STRIPE", "MOMO", "ZALO_PAY"
    
    [BsonRepresentation(BsonType.ObjectId)]
    public string? LoggedByUserId { get; set; }
}
