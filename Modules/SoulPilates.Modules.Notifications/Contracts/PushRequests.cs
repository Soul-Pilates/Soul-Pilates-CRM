namespace SoulPilates.Modules.Notifications.Contracts;

public record UpdatePreferencesRequest(
    bool Enabled,
    bool EmailFallbackEnabled,
    Dictionary<string, bool>? CategoryOverrides);

public class UnsubscribeRequest
{
    public string Endpoint { get; set; } = null!;
}
