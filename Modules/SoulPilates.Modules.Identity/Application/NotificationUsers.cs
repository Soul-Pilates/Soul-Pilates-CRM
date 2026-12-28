using MongoDB.Driver;
using SoulPilates.Modules.Identity.Contracts;

namespace SoulPilates.Modules.Identity.Application;

internal sealed class NotificationUsers(IMongoDatabase db) : INotificationUsers
{
    private readonly IMongoCollection<User> _users = db.GetCollection<User>("Users");

    public async Task<NotificationRecipient?> GetAsync(string userId) =>
        await _users.Find(u => u.Id == userId)
            .Project(u => new NotificationRecipient(u.Email, u.Role, u.NotificationPreferences)).FirstOrDefaultAsync();

    public Task<List<string?>> IdsInRolesAsync(List<string> roles) =>
        _users.Find(u => roles.Contains(u.Role)).Project(u => u.Id).ToListAsync();

    public async Task<bool> SaveAsync(string userId, NotificationPreferences preferences) =>
        (await _users.UpdateOneAsync(u => u.Id == userId,
            Builders<User>.Update.Set(u => u.NotificationPreferences, preferences))).MatchedCount > 0;
}
