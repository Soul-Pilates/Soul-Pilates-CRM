namespace SoulPilates.Modules.Identity.Contracts;

public interface INotificationUsers
{
    Task<NotificationRecipient?> GetAsync(string userId);
    Task<List<string?>> IdsInRolesAsync(List<string> roles);
    Task<bool> SaveAsync(string userId, NotificationPreferences preferences);
}

public sealed record NotificationRecipient(string Email, string Role, NotificationPreferences? NotificationPreferences);
