using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Payments.Contracts;

/// <summary>Durable order and price snapshot. _id is the numeric payOS order code.</summary>
public sealed class PayOsAttempt
{
    [BsonId] public long OrderCode { get; set; }
    public string? GatewayMethod { get; set; }
    public string Provider { get; set; } = "PAYOS";
    public string Scope { get; set; } = "";
    public string Purpose { get; set; } = ""; // DEPOSIT, FULL, PACKAGE, BALANCE
    public string ClientId { get; set; } = "";
    public string? AttendanceId { get; set; }
    public string InvoiceId { get; set; } = "";
    public string PaymentId { get; set; } = "";
    public string? ProductId { get; set; }
    public Product? PackageSnapshot { get; set; }
    public int Quantity { get; set; } = 1;
    public decimal Gross { get; set; }
    public decimal Discount { get; set; }
    public decimal Fee { get; set; }
    public decimal Amount { get; set; }
    public string Status { get; set; } = "CREATING";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? PaidAt { get; set; }
    public string? LinkId { get; set; }
    public PayOsQr? Qr { get; set; }
    public string? CheckoutUrl { get; set; }
    public string? Reference { get; set; }
    public string? StaffId { get; set; }
}

// Only the transfer instructions supplied in the signed create response.
public sealed record PayOsQr(string QrCode, string? Bin, string? AccountNumber,
    string? AccountName, string? Description);

public sealed class PaymentReview
{
    public string? Code { get; set; }
    public string? BankReference { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public string? ResolvedBy { get; set; }
    public string? Resolution { get; set; }
    public string Id { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string Provider { get; set; } = "";
    public string Reason { get; set; } = "";
    public string? Reference { get; set; }
    public string? InvoiceId { get; set; }
    public string? AttendanceId { get; set; }
    public decimal Amount { get; set; }
    public decimal? Expected { get; set; }
}
