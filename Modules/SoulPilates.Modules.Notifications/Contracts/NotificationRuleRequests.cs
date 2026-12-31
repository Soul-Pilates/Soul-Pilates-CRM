namespace SoulPilates.Modules.Notifications.Contracts;

public record UpsertRequest(bool IsEnabled, bool IsLocked, bool EmailFallbackEnabled);
