namespace SoulPilates.Core.Configuration;

/// <summary>
/// Stripe payment provider settings — bound from appsettings.json "StripeSettings" section.
/// Deposit percentage and session pricing are NOT configured here — deposit % lives in
/// GlobalSettings (admin dashboard) and session prices live on each ClassBlueprint.
/// </summary>
public class StripeSettings
{
    public bool Enabled { get; set; } = false;

    public string PublishableKey { get; set; } = "";
    public string SecretKey { get; set; } = "";
    public string WebhookSecret { get; set; } = "";

    /// <summary>ISO-4217 currency code for charges (e.g., "VND", "USD").</summary>
    public string Currency { get; set; } = "VND";
}
