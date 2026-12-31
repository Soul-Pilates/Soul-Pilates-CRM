namespace SoulPilates.Modules.Notifications.Contracts;

/// <summary>
/// VAPID identity used to sign Web Push deliveries. Bound from
/// <c>appsettings.json :: "WebPush"</c>. In production, the keys come from
/// environment variables (WEBPUSH__PUBLICKEY / WEBPUSH__PRIVATEKEY).
///
/// Generate a key pair with:
///   <c>dotnet run --project tools/GenerateVapidKeys</c>
/// or for a one-off in PowerShell:
///   <c>[System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve]::NamedCurves::nistP256)</c>
/// and base64url the public/private bytes.
/// </summary>
public class WebPushSettings
{
    /// <summary>
    /// Master toggle. When false (default), the push dispatcher logs a
    /// warning on startup and no-ops on send. Lets local dev run without
    /// generating VAPID keys.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Subject sent in the VAPID JWT — push services use this for abuse
    /// contact. Must be a <c>mailto:</c> or <c>https://</c> URI.
    /// </summary>
    public string Subject { get; set; } = "mailto:admin@soulpilates.local";

    /// <summary>Base64url-encoded uncompressed P-256 public key (65 bytes).</summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>Base64url-encoded P-256 private key (32 bytes).</summary>
    public string PrivateKey { get; set; } = string.Empty;
}
