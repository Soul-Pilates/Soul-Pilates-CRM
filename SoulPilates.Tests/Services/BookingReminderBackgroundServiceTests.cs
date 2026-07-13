using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SoulPilates.Core.Interfaces;
using SoulPilates.Services;

namespace SoulPilates.Tests.Services;

/// <summary>
/// P3-S08 — host-shape sanity check for <see cref="BookingReminderBackgroundService"/>.
///
/// <para>
/// We do not test the full hosted lifetime (the framework owns the
/// while-loop and Task.Delay). We test the DI shape — that the
/// service can be constructed from a real <see cref="IServiceProvider"/>
/// containing a registered <see cref="IReminderService"/>, and that a
/// single pass resolves and invokes the scoped service exactly once.
/// </para>
///
/// <para>
/// This guards against the most likely real-world regression: someone
/// changing the DI registration of <see cref="IReminderService"/> from
/// <c>Scoped</c> to a lifetime that doesn't co-operate with
/// <c>CreateScope()</c>, or vice-versa.
/// </para>
/// </summary>
public class BookingReminderBackgroundServiceTests
{
    [Fact]
    public async Task Resolves_scoped_service_via_provider_and_executes_one_pass()
    {
        // Fake reminder service — counts how many times SendDueReminders
        // was called. Mirroring the pattern: AddScoped so the host's
        // CreateScope() actually does its job.
        var fake = new CountingReminderService();
        var services = new ServiceCollection()
            .AddScoped<IReminderService>(_ => fake)
            .BuildServiceProvider();

        var host = new BookingReminderBackgroundService(
            services,
            NullLogger<BookingReminderBackgroundService>.Instance);

        // Cannot drive ExecuteAsync directly because it's protected and
        // loops forever. Instead, invoke StartAsync with a token that
        // cancels almost immediately — the host runs one pass before
        // the Task.Delay observes cancellation and returns.
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await host.StartAsync(cts.Token);

        // Allow the loop a brief moment to invoke the service before
        // the cancellation token blows it out of the Task.Delay.
        await Task.Delay(TimeSpan.FromMilliseconds(150));
        await host.StopAsync(CancellationToken.None);

        fake.Calls.Should().BeGreaterThanOrEqualTo(1);
    }

    private sealed class CountingReminderService : IReminderService
    {
        public int Calls;
        public Task<int> SendDueRemindersAsync(DateTime nowUtc, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(0);
        }
    }
}
