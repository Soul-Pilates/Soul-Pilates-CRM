using System.Text.Json.Serialization;

namespace SoulPilates.Modules.Payments.Contracts;

public static class CheckoutChannel
{
    public const string Card = "CARD";
    public const string Napas = "NAPAS_BANK_TRANSFER";
}

public sealed record GatewaySettings(bool Enabled, bool Sandbox, string Merchant, string? Secret, string? IpnSecret, bool NapasEnabled = false);
public sealed record GatewayForm(string Action, Dictionary<string, string> Fields);
public sealed record GatewayNotification(
    [property: JsonPropertyName("notification_type")] string Type, GatewayOrder Order, GatewayTransaction Transaction);
public sealed record GatewayOrder(
    [property: JsonPropertyName("order_invoice_number")] string Number,
    [property: JsonPropertyName("order_status")] string Status,
    [property: JsonPropertyName("order_currency")] string Currency,
    [property: JsonPropertyName("order_amount")] string Amount);
public sealed record GatewayTransaction(
    [property: JsonPropertyName("transaction_id")] string Id,
    [property: JsonPropertyName("payment_method")] string Method,
    [property: JsonPropertyName("transaction_type")] string Type,
    [property: JsonPropertyName("transaction_status")] string Status,
    [property: JsonPropertyName("transaction_currency")] string Currency,
    [property: JsonPropertyName("transaction_amount")] string Amount);

public interface ISePayGateway
{
    Task<object> StatusAsync();
    Task<(bool Card, bool Napas)> ChannelsAsync();
    Task<bool> ConfigureAsync(GatewaySettings input);
    Task<bool> AuthenticateAsync(string key);
    Task<GatewayForm> CheckoutAsync(PayOsAttempt attempt);
}

public interface IGatewayNotifications
{
    Task ReceiveGatewayAsync(GatewayNotification data);
}
