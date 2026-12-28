using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SoulPilates.Modules.Notifications;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Integration;

public sealed class NotificationWorkerTests(MongoFixture fixture) : IClassFixture<MongoFixture>
{
    [Fact]
    public async Task WorkersResolveOnceAndSeedingIsIdempotent()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(fixture.Context.Database);
        services.AddNotificationsModule(new ConfigurationBuilder().Build());
        services.AddPushWorkers();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        var workers = provider.GetServices<IHostedService>().ToList();
        Assert.Single(workers.OfType<BookingReminderBackgroundService>());
        Assert.Single(workers.OfType<RetentionReminderBackgroundService>());
        Assert.Single(workers.OfType<ReviewRequestBackgroundService>());
        Assert.Single(workers.OfType<BirthdayEmailBackgroundService>());
        Assert.Single(workers.OfType<VipEmailBackgroundService>());
        Assert.Single(workers.OfType<PushDispatcherService>());
        Assert.Single(workers.OfType<ClassReminderJob>());
        var seeder = Assert.Single(workers.OfType<NotificationSeederHostedService>());

        await seeder.StartAsync(CancellationToken.None);
        using var scope = provider.CreateScope();
        var rules = scope.ServiceProvider.GetRequiredService<INotificationRuleService>();
        var first = await rules.GetAllAsync();
        Assert.NotEmpty(first);
        Assert.Equal(0, await rules.SeedDefaultsAsync());
        Assert.Equal(first.Count, (await rules.GetAllAsync()).Count);
    }
}
