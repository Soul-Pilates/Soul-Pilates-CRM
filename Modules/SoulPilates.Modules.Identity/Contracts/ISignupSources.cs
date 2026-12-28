namespace SoulPilates.Modules.Identity.Contracts;

public interface ISignupSources
{
    Task<List<string?>> ListAsync(DateTime startUtc, DateTime endUtc, CancellationToken ct);
}
