namespace SoulPilates.Modules.Notifications.Contracts;

/// <summary>
/// Sends a birthday greeting to clients whose birthday is today. Driven by the
/// daily <c>BirthdayEmailBackgroundService</c>; idempotent per client per year.
/// </summary>
public interface IBirthdayEmailService
{
    /// <summary>Send birthday emails due "today" (studio-local). Returns the number sent.</summary>
    Task<int> SendDueBirthdayEmailsAsync(DateTime nowUtc, CancellationToken cancellationToken);
}
