namespace SoulPilates.Modules.Notifications.Contracts;

/// <summary>
/// Sends the post-first-class Google review request. Driven by the hourly
/// <c>ReviewRequestBackgroundService</c>: for each client whose FIRST attended
/// class ended ~2h ago, emails a link to the studio's Google review page.
/// Idempotent — each attendance is tagged once processed so it never re-sends.
/// </summary>
public interface IReviewRequestService
{
    /// <summary>
    /// Find and send all review requests that are now due. Returns the number of
    /// emails sent on this pass.
    /// </summary>
    Task<int> SendDueRequestsAsync(DateTime nowUtc, CancellationToken cancellationToken);
}
