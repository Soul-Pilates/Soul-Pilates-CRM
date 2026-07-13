using SoulPilates.Core.Interfaces;
using System.Threading;
using System.Threading.Tasks;

namespace SoulPilates.Tests.TestHelpers;

/// <summary>
/// No-op <see cref="IAuditLogger"/> used by service tests that don't care
/// about audit emissions. Allows production constructors to take a real
/// dependency without forcing every test to spin up a fake Mongo collection.
///
/// Tests that DO want to verify emission should use Moq directly
/// (see <c>AuditLoggerTests</c>) rather than this stub.
/// </summary>
public sealed class NoOpAuditLogger : IAuditLogger
{
    public Task LogAsync(
        string action,
        string entityType,
        string entityId,
        string? entityLabel = null,
        object? before = null,
        object? after = null,
        object? metadata = null,
        CancellationToken ct = default)
        => Task.CompletedTask;
}
