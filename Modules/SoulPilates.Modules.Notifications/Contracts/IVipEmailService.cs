namespace SoulPilates.Modules.Notifications.Contracts;

/// <summary>
/// Sends a congratulatory email the first time a client reaches VIP or Super VIP
/// status. Driven by <c>VipEmailBackgroundService</c>; idempotent per tier via
/// <c>Client.VipTierNotified</c>.
/// </summary>
public interface IVipEmailService
{
    /// <summary>Send achievement emails for clients who have newly reached a higher
    /// VIP tier than last notified. Returns the number sent.</summary>
    Task<int> SendDueVipEmailsAsync(CancellationToken cancellationToken);
}
