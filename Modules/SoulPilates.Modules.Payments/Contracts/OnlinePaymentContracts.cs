using System.Text.Json;

namespace SoulPilates.Modules.Payments.Contracts;

public sealed record PayOsOptions(bool Enabled, string? ClientId, string? ApiKey, string? ChecksumKey, string? ReturnUrl);
public sealed record PayOsStatus(bool Enabled, bool Configured, string? ReturnUrl);
public sealed record PayOsLink(long OrderCode, string Status, decimal Amount, DateTime ExpiresAt, string? CheckoutUrl,
    string? LinkId = null, PayOsQr? Qr = null, GatewayForm? Card = null, GatewayForm? Napas = null);
public sealed record PayOsReceipt(long OrderCode, string LinkId, decimal Amount, string Reference);
public sealed record PayOsResult(long OrderCode, string LinkId, decimal Amount, string Status,
    decimal AmountPaid, string? Reference = null, string? CheckoutUrl = null, PayOsQr? Qr = null);

public interface IPayOsGateway
{
    Task<PayOsStatus> StatusAsync();
    Task<PayOsStatus> ConfigureAsync(PayOsOptions options);
    Task<PayOsResult> CreateAsync(PayOsAttempt attempt);
    Task<PayOsResult> LookupAsync(long orderCode, bool cancel = false);
    Task<PayOsReceipt?> VerifyAsync(JsonElement payload);
}

public interface IPayOsService
{
    Task UndoCashBalanceAsync(string invoiceId, string paymentId, string actorId, string reason);
    Task<string> CancelBookingQrAsync(string attendanceId, long orderCode, string? clientId, string? guestToken);
    Task<PayOsLink> PackageAsync(Product product, string clientId, string? channel = null);
    Task<PayOsLink> BalanceAsync(string attendanceId, string? clientId, string? staffId, string method, decimal? expected, long? cashOrderCode = null);
    Task<bool> WebhookAsync(JsonElement payload);
    Task<string?> StatusAsync(long orderCode, string linkId);
    Task ReconcileAsync();
}
