using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SoulPilates.Tests.Fixtures;

namespace SoulPilates.Tests.Services.Email;

public sealed class EmailRecipientTests(MongoFixture fixture) : IClassFixture<MongoFixture>
{
    [Fact]
    public async Task Missing_recipient_is_logged_before_rendering_or_redirecting()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SmtpSettings:Enabled"] = "true",
            ["SmtpSettings:TestMode"] = "true"
        }).Build();
        var logs = new EmailLogService(fixture.Context.Database);
        var service = new EmailService(config, NullLogger<EmailService>.Instance, emailLogService: logs);

        await service.SendPasswordResetEmailAsync("  ", "Mai", "sensitive-test-token");
        var entry = Assert.Single((await logs.QueryAsync(1, 10)).Items);
        Assert.Equal("FAILED", entry.Status);
        Assert.Equal("Missing recipient address.", entry.Error);
        Assert.Equal(nameof(EmailService.SendPasswordResetEmailAsync), entry.Subject);
        Assert.Null(entry.HtmlBody);
        Assert.Null(entry.RedirectedTo);
    }
}
