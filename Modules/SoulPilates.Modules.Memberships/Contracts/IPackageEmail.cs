namespace SoulPilates.Modules.Memberships.Contracts;

public interface IPackageEmail
{
    /// <summary>
    /// P5-PWA — generic styled email used by
    /// <see cref="Services.NotificationPublisher"/> as the fallback
    /// delivery channel when push fails or no devices are registered for
    /// the target user. Same SMTP-disabled silent-noop contract as the
    /// rest of the methods.
    /// </summary>
    /// <param name="toEmail">Recipient address; blank → no-op.</param>
    /// <param name="subject">Bare subject line (no chrome added).</param>
    /// <param name="heading">Big H2 inside the email card. Often matches the push title.</param>
    /// <param name="bodyText">One-line body (already plaintext — will be HTML-encoded).</param>
    /// <param name="ctaUrl">Optional deep-link target — renders a button when supplied.</param>
    /// <param name="ctaLabel">Button label; defaults to "Open in Soul Pilates" when omitted.</param>
    Task SendGenericAsync(string toEmail, string subject, string heading, string bodyText,
        string? ctaUrl = null, string? ctaLabel = null);
}
